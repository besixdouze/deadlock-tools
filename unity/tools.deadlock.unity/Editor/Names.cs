// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// The names a package's assets get in a Unity project. The same package always gets the same names, so sending a
    /// hero again updates the assets that are there, and references to them stay.
    /// </summary>
    internal static class Names
    {
        public const string DefaultDestination = "Assets/DeadlockTools";
        private const int MaxLength = 96;

        /// <summary>Letters, digits and underscores only: safe in a file name everywhere.</summary>
        public static string AssetName(string text, string fallback)
        {
            var name = new StringBuilder();
            foreach (var c in text ?? "")
            {
                var keep = c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9';
                if (keep)
                {
                    name.Append(c);
                }
                else if (name.Length > 0 && name[name.Length - 1] != '_')
                {
                    name.Append('_');
                }
            }

            var result = name.ToString().Trim('_');
            return result.Length == 0 ? fallback : result.Substring(0, Math.Min(result.Length, MaxLength));
        }

        /// <summary>The hero's folder and file name, e.g. Mo_Krill.</summary>
        public static string Hero(PackageManifest package) => AssetName(package.HeroName, AssetName(package.HeroId, "Hero"));

        /// <summary>The readable clip names by glTF name: "Haze | weapon_stand_idle" becomes weapon_stand_idle.</summary>
        public static Dictionary<string, string> Clips(IEnumerable<PackageClip> clips)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, string>();
            foreach (var clip in clips)
            {
                var split = clip.ActionName.IndexOf(" | ", StringComparison.Ordinal);
                var readable = split < 0 ? clip.ActionName : clip.ActionName.Substring(split + 3);
                result[clip.GltfName] = Unique(AssetName(readable, "clip"), taken);
            }

            return result;
        }

        /// <summary>The name, with _2, _3 and so on after it when it is taken. File names on Windows ignore case.</summary>
        public static string Unique(string name, HashSet<string> taken)
        {
            var candidate = name;
            for (var n = 2; !taken.Add(candidate); n++)
            {
                candidate = $"{name}_{n}";
            }

            return candidate;
        }

        /// <summary>A folder under Assets. Throws <see cref="ArgumentException"/> with a plain reason.</summary>
        public static string CleanDestination(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return DefaultDestination;
            }

            var parts = path.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0] != "Assets")
            {
                throw new ArgumentException($"destination must be a folder under Assets, not \"{path}\".");
            }

            if (parts.Any(part => part.Any(c => !(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == ' ')) || part.Trim() != part))
            {
                throw new ArgumentException($"destination \"{path}\" may only use letters, digits, spaces, hyphens and underscores in its folder names.");
            }

            var clean = string.Join("/", parts);
            if (clean.Length > 120)
            {
                throw new ArgumentException("destination is too long; 120 characters at most.");
            }

            return clean;
        }
    }
}
