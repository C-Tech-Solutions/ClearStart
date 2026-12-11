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
        // A symbolic link to a file kept elsewhere (settings shared between PCs) is written through: putting a file
        // in its place would break the link. So is a file in a folder that takes no second file.
        if (IsLink(file) || Beside(file, text) is not { } beside)
        {
            File.WriteAllText(file, text);
            return;
        }

        try
        {
            File.Move(beside, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program has the file open in a way that lets it be written but not replaced. Written in
            // place, as it always was; if that fails too, the caller hears of it.
            try
            {
                File.WriteAllText(file, text);
            }
            finally
            {
                Delete(beside);
            }
        }
    }

    /// <summary>
    /// Writes the text into a file beside the one meant and says which, or says null where no such file can be made.
    /// One that could be made but not filled (a full disk) is the caller's to hear of: writing in place then would
    /// empty the good file first and could fail the same way.
    /// </summary>
    private static string? Beside(string file, string text)
    {
        string beside = file + ".tmp";
        FileStream stream;
        try
        {
            stream = new FileStream(beside, FileMode.Create, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        try
        {
            using (stream)
            {
                stream.Write(Utf8.GetBytes(text));
                // On the disk before it takes the file's place: Windows can otherwise record the change of name
                // before the text, and a power cut between the two would leave a file of nothing.
                stream.Flush(flushToDisk: true);
            }
        }
        catch
        {
            Delete(beside);
            throw;
        }
        return beside;
    }

    private static bool IsLink(string file)
    {
        try
        {
            return File.Exists(file) && File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Delete(string beside)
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
