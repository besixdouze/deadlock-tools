// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// Copies a package's textures into the project and makes its materials, for the render pipeline the project uses:
    /// Universal (URP), High Definition (HDRP) or Built-in. A material somebody edited since is kept as it is.
    /// </summary>
    internal sealed class HeroMaterials
    {
        public const string Folder = "Materials";
        public const string TextureFolder = "Textures";
        private const string Stamp = "deadlock-tools:";

        private enum Pipeline
        {
            BuiltIn,
            Universal,
            HighDefinition,
        }

        private readonly Gltf gltf;
        private readonly string packageFolder;
        private readonly string heroFolder;
        private readonly Pipeline pipeline = Current();

        public HeroMaterials(Gltf gltf, string packageFolder, string heroFolder)
        {
            this.gltf = gltf;
            this.packageFolder = packageFolder;
            this.heroFolder = heroFolder;
        }

        public int Textures { get; private set; }

        public int Count => gltf.Materials.Count;

        /// <summary>Two-sided materials the project's shader draws from the front only.</summary>
        public List<string> OneSided { get; } = new List<string>();

        /// <summary>Materials that show the average of the colours painted on the mesh, because HDRP has no shader for them.</summary>
        public List<string> Averaged { get; } = new List<string>();

        /// <summary>Materials left alone because they were changed in the project.</summary>
        public List<string> Kept { get; } = new List<string>();

        public string PipelineName => pipeline switch
        {
            Pipeline.Universal => "Universal Render Pipeline",
            Pipeline.HighDefinition => "High Definition Render Pipeline",
            _ => "Built-in Render Pipeline",
        };

        /// <summary>The asset name of each of the glTF's materials, in its order. The importer finds them by it.</summary>
        public static List<string> NamesOf(Gltf gltf)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return gltf.Materials.Select(m => Names.Unique(Names.AssetName(Gltf.Text(m, "name"), "material"), taken)).ToList();
        }

        /// <summary>
        /// The average colour, as light, painted on the parts of every material that has any. The usual shaders leave a
        /// mesh's own colours out, so hair or metal that gets its colour from them would be white.
        /// </summary>
        private static Dictionary<int, Color> PaintOf(Gltf gltf)
        {
            var sums = new Dictionary<int, Color>();
            var counts = new Dictionary<int, int>();
            foreach (var part in gltf.Meshes.SelectMany(mesh => Gltf.Items(mesh, "primitives")))
            {
                var material = Gltf.Int(part, "material", -1);
                var accessor = Gltf.Int(Gltf.Child(part, "attributes"), "COLOR_0", -1);
                if (material < 0 || accessor < 0)
                {
                    continue;
                }

                // Parts share one list of corners, so only those this one uses count.
                var values = gltf.Floats(accessor, 4);
                var corners = gltf.Wholes(Gltf.Int(part, "indices", -1), 1);
                sums.TryGetValue(material, out var sum);
                counts.TryGetValue(material, out var count);
                foreach (var corner in corners)
                {
                    sum += new Color(values[corner * 4], values[corner * 4 + 1], values[corner * 4 + 2], 1);
                }

                sums[material] = sum;
                counts[material] = count + corners.Length;
            }

            return sums.Where(s => counts[s.Key] > 0).ToDictionary(s => s.Key, s => s.Value / counts[s.Key]);
        }

        public void Import()
        {
            var parts = gltf.Materials.Select(m => new Part(gltf, m)).ToList();
            foreach (var painted in PaintOf(gltf))
            {
                parts[painted.Key].Paint = painted.Value;
            }

            Directory.CreateDirectory($"{heroFolder}/{TextureFolder}");
            Directory.CreateDirectory($"{heroFolder}/{Folder}");

            // First every file at once, then the settings that need the imported texture.
            var wanted = new Dictionary<string, Use>();
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var part in parts)
                {
                    part.Color = Copy(part.ColorFile, part.Cut || part.Blend ? Use.SeeThroughColor : Use.Color, wanted);
                    part.Normal = Copy(part.NormalFile, Use.Normal, wanted);
                    part.Glow = Copy(part.GlowFile, Use.Color, wanted);
                    part.Mask = MakeMask(part, wanted);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            foreach (var pair in wanted)
            {
                Configure(pair.Key, pair.Value);
            }

            Textures = wanted.Count;
            var names = NamesOf(gltf);
            for (var i = 0; i < parts.Count; i++)
            {
                Save(parts[i], names[i]);
                if (pipeline == Pipeline.BuiltIn && parts[i].TwoSided && !parts[i].Paint.HasValue)
                {
                    OneSided.Add(names[i]);
                }

                if (pipeline == Pipeline.HighDefinition && parts[i].Paint.HasValue)
                {
                    Averaged.Add(names[i]);
                }
            }
        }

        private static Pipeline Current()
        {
            var type = GraphicsSettings.currentRenderPipeline == null ? "" : GraphicsSettings.currentRenderPipeline.GetType().Name;
            return type.StartsWith("Universal", StringComparison.Ordinal) ? Pipeline.Universal
                : type.StartsWith("HDRenderPipeline", StringComparison.Ordinal) ? Pipeline.HighDefinition
                : Pipeline.BuiltIn;
        }

        // ---------------------------------------------------------------- textures

        private enum Use
        {
            Color,
            SeeThroughColor,
            Normal,
            Mask,
        }

        private string Copy(string file, Use use, Dictionary<string, Use> wanted)
        {
            if (file == null)
            {
                return null;
            }

            var source = PackageManifest.Inside(packageFolder, file);
            var target = $"{heroFolder}/{TextureFolder}/{Path.GetFileName(source)}";
            if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(source)))
            {
                File.Copy(source, target, true);
                AssetDatabase.ImportAsset(target);
            }

            wanted[target] = use;
            return target;
        }

        /// <summary>
        /// glTF keeps occlusion, roughness and metal in red, green and blue; all three of Unity's pipelines read metal
        /// from red, occlusion from green and smoothness, the opposite of roughness, from alpha. Same values, new places.
        /// </summary>
        private string MakeMask(Part part, Dictionary<string, Use> wanted)
        {
            if (part.SurfaceFile == null)
            {
                return null;
            }

            var source = PackageManifest.Inside(packageFolder, part.SurfaceFile);
            var bytes = File.ReadAllBytes(source);
            var factors = part.Metal == 1 && part.Rough == 1 ? "" : $"_m{Mathf.RoundToInt(part.Metal * 100)}_r{Mathf.RoundToInt(part.Rough * 100)}";
            var target = $"{heroFolder}/{TextureFolder}/{Path.GetFileNameWithoutExtension(source)}{factors}_mask.png";
            var stamp = Stamp + Hash(bytes);
            if (!wanted.ContainsKey(target) && (!File.Exists(target) || AssetImporter.GetAtPath(target)?.userData != stamp))
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                try
                {
                    if (!texture.LoadImage(bytes))
                    {
                        throw new InvalidDataException($"{part.SurfaceFile} is not a readable image.");
                    }

                    var pixels = texture.GetPixels32();
                    for (var i = 0; i < pixels.Length; i++)
                    {
                        var p = pixels[i];
                        pixels[i] = new Color32((byte)Mathf.RoundToInt(p.b * part.Metal), part.HasOcclusion ? p.r : (byte)255, 0,
                            (byte)(255 - Mathf.RoundToInt(p.g * part.Rough)));
                    }

                    var mask = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false, true);
                    mask.SetPixels32(pixels);
                    File.WriteAllBytes(target, mask.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(mask);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                }

                AssetDatabase.ImportAsset(target);
                stamps[target] = stamp;
            }

            wanted[target] = Use.Mask;
            return target;
        }

        private readonly Dictionary<string, string> stamps = new Dictionary<string, string>();

        private void Configure(string path, Use use)
        {
            if (!(AssetImporter.GetAtPath(path) is TextureImporter importer))
            {
                throw new InvalidDataException($"Unity did not import the texture {path}. The Console says why.");
            }

            var type = use == Use.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            var color = use == Use.Color || use == Use.SeeThroughColor;
            var clear = use == Use.SeeThroughColor;
            importer.GetSourceTextureWidthAndHeight(out var width, out var height);
            var size = Mathf.Max(width, height) > 2048 ? 4096 : 2048;
            var changed = false;
            if (importer.textureType != type)
            {
                importer.textureType = type;
                changed = true;
            }

            if (importer.sRGBTexture != color && type == TextureImporterType.Default)
            {
                importer.sRGBTexture = color;
                changed = true;
            }

            if (importer.alphaIsTransparency != clear && type == TextureImporterType.Default)
            {
                importer.alphaIsTransparency = clear;
                changed = true;
            }

            if (importer.maxTextureSize < size)
            {
                importer.maxTextureSize = size;
                changed = true;
            }

            if (stamps.TryGetValue(path, out var stamp) && importer.userData != stamp)
            {
                importer.userData = stamp;
                changed = true;
            }

            if (changed)
            {
                importer.SaveAndReimport();
            }
        }

        // ---------------------------------------------------------------- materials

        private void Save(Part part, string name)
        {
            var path = $"{heroFolder}/{Folder}/{name}.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null && !EditorUtility.IsDirty(existing))
            {
                // Another program may have changed the file while Unity was in the background.
                AssetDatabase.ImportAsset(path);
                existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            }

            if (existing != null && AssetImporter.GetAtPath(path).userData != Stamp + Fingerprint(existing))
            {
                Kept.Add(name);
                return;
            }

            var material = Make(part);
            material.name = name;
            if (existing == null)
            {
                AssetDatabase.CreateAsset(material, path);
            }
            else
            {
                existing.shader = material.shader;
                existing.CopyPropertiesFromMaterial(material);
                EditorUtility.SetDirty(existing);
                UnityEngine.Object.DestroyImmediate(material);
            }

            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadAssetAtPath<Material>(path));
            // Taken after the pipeline has had its turn with the new material, so only a person's change differs.
            var importer = AssetImporter.GetAtPath(path);
            importer.userData = Stamp + Fingerprint(AssetDatabase.LoadAssetAtPath<Material>(path));
            importer.SaveAndReimport();
        }

        private static string Fingerprint(Material material) => Hash(Encoding.UTF8.GetBytes(EditorJsonUtility.ToJson(material)));

        private static string Hash(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(bytes), 0, 12).Replace("-", "").ToLowerInvariant();
        }

        private Material Make(Part part)
        {
            var shader = pipeline switch
            {
                // The particle shaders are the same surfaces, but they show the colours painted on the mesh.
                Pipeline.Universal => part.Paint.HasValue ? "Universal Render Pipeline/Particles/Lit" : "Universal Render Pipeline/Lit",
                Pipeline.HighDefinition => "HDRP/Lit",
                _ => part.Paint.HasValue ? "Particles/Standard Surface" : "Standard",
            };
            var material = new Material(Shader.Find(shader) ?? throw new InvalidDataException($"The project has no \"{shader}\" shader."));
            var color = Load(part.Color);
            var normal = Load(part.Normal);
            var mask = Load(part.Mask);
            var glow = Load(part.Glow);
            // glTF's factors are linear; an ordinary colour property is not, an HDR one is.
            var tint = part.Tint.gamma;
            if (pipeline == Pipeline.HighDefinition && part.Paint.HasValue)
            {
                // HDRP has no shader that shows painted colours on a skinned mesh: their average is the closest.
                tint = (part.Tint * part.Paint.Value).gamma;
                tint.a = part.Tint.a;
            }

            var glows = part.GlowColor.maxColorComponent > 0;

            switch (pipeline)
            {
                case Pipeline.Universal:
                    material.SetTexture("_BaseMap", color);
                    material.SetColor("_BaseColor", tint);
                    material.SetFloat("_Metallic", part.Metal);
                    material.SetFloat("_Smoothness", mask != null ? 1 : 1 - part.Rough);
                    Set(material, "_BumpMap", normal, "_NORMALMAP");
                    Set(material, "_MetallicGlossMap", mask, "_METALLICSPECGLOSSMAP");
                    if (!part.Paint.HasValue)
                    {
                        Set(material, "_OcclusionMap", part.HasOcclusion ? mask : null, "_OCCLUSIONMAP");
                    }

                    Glow(material, "_EmissionMap", "_EmissionColor", "_EMISSION", glow, glows ? part.GlowColor : Color.black);
                    material.SetFloat("_Cull", (float)(part.TwoSided ? CullMode.Off : CullMode.Back));
                    material.SetFloat("_AlphaClip", part.Cut ? 1 : 0);
                    material.SetFloat("_Cutoff", part.CutAt);
                    material.SetFloat("_Surface", part.Blend ? 1 : 0);
                    material.SetFloat("_Blend", part.Additive ? 2 : 0);
                    Keyword(material, "_ALPHATEST_ON", part.Cut);
                    Keyword(material, "_SURFACE_TYPE_TRANSPARENT", part.Blend);
                    BlendState(material, part, "_SrcBlend", "_DstBlend", "_ZWrite");
                    if (material.HasProperty("_SrcBlendAlpha"))
                    {
                        material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                        material.SetFloat("_DstBlendAlpha", (float)(part.Additive ? BlendMode.One : part.Blend ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
                    }

                    break;

                case Pipeline.HighDefinition:
                    material.SetTexture("_BaseColorMap", color);
                    material.SetColor("_BaseColor", tint);
                    material.SetFloat("_Metallic", part.Metal);
                    material.SetFloat("_Smoothness", 1 - part.Rough);
                    material.SetTexture("_NormalMap", normal);
                    material.SetTexture("_MaskMap", mask);
                    material.SetTexture("_EmissiveColorMap", glow);
                    material.SetColor("_EmissiveColor", glows ? part.GlowColor : Color.black);
                    material.SetFloat("_DoubleSidedEnable", part.TwoSided ? 1 : 0);
                    material.SetFloat("_AlphaCutoffEnable", part.Cut ? 1 : 0);
                    material.SetFloat("_AlphaCutoff", part.CutAt);
                    material.SetFloat("_SurfaceType", part.Blend ? 1 : 0);
                    material.SetFloat("_BlendMode", part.Additive ? 1 : 0);
                    ValidateHighDefinition(material);
                    break;

                default:
                    material.SetTexture("_MainTex", color);
                    material.SetColor("_Color", tint);
                    material.SetFloat("_Metallic", part.Metal);
                    material.SetFloat("_Glossiness", part.Paint.HasValue && mask != null ? 1 : 1 - part.Rough);
                    if (part.Paint.HasValue)
                    {
                        material.SetFloat("_Cull", (float)(part.TwoSided ? CullMode.Off : CullMode.Back));
                    }
                    else
                    {
                        material.SetFloat("_GlossMapScale", 1);
                        material.SetTexture("_OcclusionMap", part.HasOcclusion ? mask : null);
                    }

                    Set(material, "_BumpMap", normal, "_NORMALMAP");
                    Set(material, "_MetallicGlossMap", mask, "_METALLICGLOSSMAP");
                    Glow(material, "_EmissionMap", "_EmissionColor", "_EMISSION", glow, glows ? part.GlowColor : Color.black);
                    // Opaque, cutout or fade in both shaders' own numbers. Only the particle shader has a two-sided switch.
                    material.SetFloat("_Mode", part.Blend ? 2 : part.Cut ? 1 : 0);
                    material.SetFloat("_Cutoff", part.CutAt);
                    Keyword(material, "_ALPHATEST_ON", part.Cut);
                    Keyword(material, "_ALPHABLEND_ON", part.Blend);
                    BlendState(material, part, "_SrcBlend", "_DstBlend", "_ZWrite");
                    break;
            }

            return material;
        }

        private static Texture2D Load(string path) => path == null ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(path);

        private static void Set(Material material, string property, Texture texture, string keyword)
        {
            material.SetTexture(property, texture);
            Keyword(material, keyword, texture != null);
        }

        private static void Glow(Material material, string map, string color, string keyword, Texture texture, Color value)
        {
            material.SetTexture(map, texture);
            material.SetColor(color, value);
            var on = value.maxColorComponent > 0;
            Keyword(material, keyword, on);
            material.globalIlluminationFlags = on ? MaterialGlobalIlluminationFlags.BakedEmissive : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        private static void BlendState(Material material, Part part, string from, string to, string depth)
        {
            material.SetFloat(from, (float)(part.Blend ? BlendMode.SrcAlpha : BlendMode.One));
            material.SetFloat(to, (float)(part.Additive ? BlendMode.One : part.Blend ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
            material.SetFloat(depth, part.Blend ? 0 : 1);
            material.SetOverrideTag("RenderType", part.Blend ? "Transparent" : part.Cut ? "TransparentCutout" : "Opaque");
            material.renderQueue = (int)(part.Blend ? RenderQueue.Transparent : part.Cut ? RenderQueue.AlphaTest : RenderQueue.Geometry);
        }

        private static void Keyword(Material material, string keyword, bool on)
        {
            if (on)
            {
                material.EnableKeyword(keyword);
            }
            else
            {
                material.DisableKeyword(keyword);
            }
        }

        /// <summary>HDRP works its keywords and passes out itself. Asked by name: the package does not depend on HDRP.</summary>
        private static void ValidateHighDefinition(Material material)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("UnityEngine.Rendering.HighDefinition.HDMaterial")).FirstOrDefault(t => t != null);
            var validate = type?.GetMethod("ValidateMaterial", new[] { typeof(Material) })
                ?? throw new InvalidDataException("This version of the High Definition Render Pipeline has no HDMaterial.ValidateMaterial.");
            validate.Invoke(null, new object[] { material });
        }

        /// <summary>One glTF material, with glTF's own values for what it leaves out.</summary>
        private sealed class Part
        {
            public readonly string ColorFile, NormalFile, SurfaceFile, GlowFile;
            public readonly Color Tint, GlowColor;
            public readonly float Metal, Rough, CutAt;
            public readonly bool HasOcclusion, TwoSided, Cut, Blend, Additive;
            public string Color, Normal, Mask, Glow;   // paths in the project
            public Color? Paint;                       // the average colour painted on the mesh

            public Part(Gltf gltf, Dictionary<string, object> material)
            {
                var pbr = Gltf.Child(material, "pbrMetallicRoughness");
                ColorFile = gltf.ImageFile(Gltf.Child(pbr, "baseColorTexture"));
                NormalFile = gltf.ImageFile(Gltf.Child(material, "normalTexture"));
                GlowFile = gltf.ImageFile(Gltf.Child(material, "emissiveTexture"));
                var surface = gltf.ImageFile(Gltf.Child(pbr, "metallicRoughnessTexture"));
                var occlusion = gltf.ImageFile(Gltf.Child(material, "occlusionTexture"));
                // The app writes both into one image. Should they ever differ, the surface wins and occlusion is off.
                SurfaceFile = surface;
                HasOcclusion = surface != null && surface == occlusion;
                var tint = Gltf.Floats(pbr, "baseColorFactor", 1, 1, 1, 1);
                Tint = new Color(tint[0], tint[1], tint[2], tint[3]);
                var glow = Gltf.Floats(material, "emissiveFactor", 0, 0, 0);
                GlowColor = new Color(glow[0], glow[1], glow[2]);
                Metal = Gltf.Float(pbr, "metallicFactor", 1);
                Rough = Gltf.Float(pbr, "roughnessFactor", 1);
                CutAt = Gltf.Float(material, "alphaCutoff", 0.5f);
                TwoSided = material.TryGetValue("doubleSided", out var both) && both is true;
                var mode = Gltf.Text(material, "alphaMode") ?? "OPAQUE";
                Cut = mode == "MASK";
                Blend = mode == "BLEND";
                // glTF has no word for adding light; the exporter keeps the game's own switches beside the material.
                var switches = Gltf.Child(Gltf.Child(Gltf.Child(material, "extras"), "vmat"), "IntParams");
                Additive = Blend && Gltf.Int(switches, "F_ADDITIVE_BLEND", 0) == 1;
            }
        }
    }
}
