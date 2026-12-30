using System.Text;
using DeadlockTools.Core.Audio;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Core.Export;
using DeadlockTools.Source2.Vpk;

namespace DeadlockTools.Source2.Audio;

/// <summary>
/// Writes sounds into the export folder: <c>Audio/&lt;speaker&gt;/&lt;group&gt;/&lt;the game's file name&gt;.mp3</c>, and a list of
/// what is said. They are plain files, not packages: there is nothing to import.
/// </summary>
public sealed class SoundExporter(GameSession session)
{
    /// <summary>A sound that cannot be read is reported and left out; the others are written.</summary>
    /// <param name="known">Everything the speaker has (<see cref="SoundCatalog.LinesWithReplies"/>), for the list: earlier exports stay in it.</param>
    public SoundExportResult Export(Speaker speaker, IReadOnlyList<SoundLine> lines, IReadOnlyList<SoundLine> known, string exportFolder, SoundFormat format, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        var folder = SoundExport.SpeakerFolder(exportFolder, speaker);
        Directory.CreateDirectory(folder);
        var problems = new List<string>();
        var written = 0;
        long bytes = 0;
        try
        {
            foreach (var (place, line) in lines.Index())
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new JobProgress("Saving sounds", place + 1, lines.Count));
                try
                {
                    var stored = SoundReader.Read(session, line.Path);
                    var (data, extension) = format == SoundFormat.Wav && stored.Extension != ".wav"
                        ? (SoundReader.Decode(stored, line.Path).ToWav(), ".wav")
                        : (stored.Bytes, stored.Extension);
                    var target = SoundExport.GroupFolder(folder, line);
                    Directory.CreateDirectory(target);
                    File.WriteAllBytes(Path.Combine(target, line.FileName + extension), data);
                    written++;
                    bytes += data.Length;
                }
                catch (AssetFailureException e)
                {
                    problems.Add($"{FailureKinds.Describe(e.Kind)}: {e.Message}");
                }
            }
        }
        finally
        {
            // With the mark at the start Excel reads it as UTF-8. Written after a stop too, for what is there by then.
            File.WriteAllText(SoundExport.ListPath(folder, speaker), SoundExport.List(folder, known), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        return new SoundExportResult(folder, written, bytes, problems);
    }
}
