// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.IO;
using System.Text;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// The file a hero is in a Unity project: Haze.deadlockhero. It is a standard binary glTF 2.0 file (GLB: the glTF's
    /// JSON, then its buffer) with one more block, the package's manifest.json. One file holds the whole hero apart from
    /// its textures, so Unity can import it again at any time without the app or the export folder. It has its own
    /// extension so that a general glTF importer in the project does not import it a second time.
    /// </summary>
    internal sealed class HeroFile
    {
        private const uint Magic = 0x46546C67;      // glTF
        private const uint JsonBlock = 0x4E4F534A;  // JSON
        private const uint BinaryBlock = 0x004E4942; // BIN
        private const uint ManifestBlock = 0x4D544C44; // DLTM; readers must skip a block type they do not know

        public string Gltf { get; private set; }
        public ArraySegment<byte> Buffer { get; private set; }
        public string Manifest { get; private set; }

        public static void Write(string path, byte[] gltf, byte[] buffer, byte[] manifest)
        {
            var length = 12L + 8 + Padded(gltf.Length) + 8 + Padded(buffer.Length) + 8 + Padded(manifest.Length);
            if (length > int.MaxValue)
            {
                throw new InvalidDataException("The hero is larger than 2 GB.");
            }

            using var file = new BinaryWriter(File.Create(path));
            file.Write(Magic);
            file.Write(2u);
            file.Write((uint)length);
            WriteBlock(file, JsonBlock, gltf, (byte)' ');
            WriteBlock(file, BinaryBlock, buffer, 0);
            WriteBlock(file, ManifestBlock, manifest, (byte)' ');
        }

        public static HeroFile Read(byte[] bytes)
        {
            if (bytes.Length < 12 || BitConverter.ToUInt32(bytes, 0) != Magic || BitConverter.ToUInt32(bytes, 4) != 2)
            {
                throw new InvalidDataException("This is not a hero file.");
            }

            var result = new HeroFile();
            var at = 12L;
            while (at + 8 <= bytes.Length)
            {
                var size = BitConverter.ToUInt32(bytes, (int)at);
                var type = BitConverter.ToUInt32(bytes, (int)at + 4);
                at += 8;
                if (at + size > bytes.Length)
                {
                    throw new InvalidDataException("The hero file is cut short.");
                }

                switch (type)
                {
                    case JsonBlock: result.Gltf = Encoding.UTF8.GetString(bytes, (int)at, (int)size); break;
                    case BinaryBlock: result.Buffer = new ArraySegment<byte>(bytes, (int)at, (int)size); break;
                    case ManifestBlock: result.Manifest = Encoding.UTF8.GetString(bytes, (int)at, (int)size); break;
                }

                at += size;
            }

            if (result.Gltf == null || result.Buffer.Array == null || result.Manifest == null)
            {
                throw new InvalidDataException("The hero file is not complete.");
            }

            return result;
        }

        private static long Padded(long size) => (size + 3) / 4 * 4;

        private static void WriteBlock(BinaryWriter file, uint type, byte[] data, byte padding)
        {
            var size = Padded(data.Length);
            file.Write((uint)size);
            file.Write(type);
            file.Write(data);
            for (var i = (long)data.Length; i < size; i++)
            {
                file.Write(padding);
            }
        }
    }
}
