using System.Text;

namespace DeadlockTools.Core.Audio;

/// <summary>What an export writes.</summary>
public enum SoundFormat
{
    /// <summary>The file as the game stores it: MP3. Nothing is encoded again.</summary>
    Original,

    /// <summary>Decoded to 16-bit WAV.</summary>
    Wav,
}

/// <summary>What was written.</summary>
/// <param name="Folder">The speaker's folder, with one folder per group in it.</param>
/// <param name="Problems">One line for each sound that could not be written.</param>
public sealed record SoundExportResult(string Folder, int Written, long Bytes, IReadOnlyList<string> Problems);

/// <summary>Where exported sounds go, and the list that says what each one says.</summary>
public static class SoundExport
{
    /// <summary>In the export folder, beside the packages.</summary>
    public const string FolderName = "Audio";

    public static string SpeakerFolder(string exportFolder, Speaker speaker) => Path.Combine(exportFolder, FolderName, FileSafe(speaker.Name));

    /// <summary>Heroes have a folder for each group; the others have one kind of line only.</summary>
    public static string GroupFolder(string speakerFolder, SoundLine line) =>
        line.Group == SoundGroup.Lines ? speakerFolder : Path.Combine(speakerFolder, SoundRules.Title(line.Group));

    public static string ListPath(string speakerFolder, Speaker speaker) => Path.Combine(speakerFolder, $"{FileSafe(speaker.Name)} lines.csv");

    /// <summary>
    /// The list as a table that opens in Excel: every sound of the speaker that is in the folder, from this export or an
    /// earlier one, with what is said.
    /// </summary>
    public static string List(string speakerFolder, IEnumerable<SoundLine> lines)
    {
        var text = new StringBuilder("File,Group,About,Text\r\n");
        foreach (var line in lines)
        {
            var folder = GroupFolder(speakerFolder, line);
            foreach (var extension in new[] { ".mp3", ".wav" })
            {
                var file = Path.Combine(folder, line.FileName + extension);
                if (File.Exists(file))
                {
                    text.AppendJoin(',', new[] { Path.GetRelativePath(speakerFolder, file), SoundRules.Title(line.Group), line.Title, line.Text ?? "" }.Select(Cell)).Append("\r\n");
                }
            }
        }

        return text.ToString();
    }

    private static string Cell(string value) =>
        value.AsSpan().ContainsAny(",\"\r\n") ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;

    private static string FileSafe(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => bad.Contains(c) ? '_' : c)]).Trim(' ', '.');
    }
}
