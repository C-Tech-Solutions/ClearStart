using System.Text;

namespace ClearStart;

/// <summary>
/// Writes a file so that it is never found half written: the text goes into a file beside it, which then takes its
/// place in one step. A crash or a power cut in the middle leaves the file as it was before.
/// </summary>
internal static class WholeFile
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes the text as UTF-8 with no byte order mark, as <see cref="File.WriteAllText(string, string?)"/> does.</summary>
    public static void Write(string file, string text)
    {
        string beside = file + ".tmp";
        try
        {
            // A link to a file kept elsewhere (settings shared between PCs) is written through: putting a file in
            // its place would break the link.
            if (File.Exists(file) && File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            {
                File.WriteAllText(file, text);
                return;
            }

            using (var stream = new FileStream(beside, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(Utf8.GetBytes(text));
                // On the disk before it takes the file's place: Windows can otherwise record the change of name
                // before the text, and a power cut between the two would leave a file of nothing.
                stream.Flush(flushToDisk: true);
            }
            File.Move(beside, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program has the file open in a way that lets it be written but not replaced, or the folder
            // takes no second file. Written in place, as it always was; if that fails too, the caller hears of it.
            try
            {
                File.WriteAllText(file, text);
            }
            finally
            {
                try
                {
                    File.Delete(beside);
                }
                catch (Exception)
                {
                    // Left behind: the next save writes over it.
                }
            }
        }
    }
}
