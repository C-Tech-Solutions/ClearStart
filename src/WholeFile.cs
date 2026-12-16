using System.Text;

namespace ClearStart;

/// <summary>
/// Writes a file so that it is never found half written: the text goes into a file beside it, which then takes its
/// place in one step. A crash or a power cut in the middle leaves the file as it was before.
/// </summary>
internal static class WholeFile
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // Windows' ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL and ERROR_DISK_QUOTA_EXCEEDED, as .NET hands them on.
    private const int DiskFull = unchecked((int)0x80070070);
    private const int HandleDiskFull = unchecked((int)0x80070027);
    private const int QuotaExceeded = unchecked((int)0x8007050F);

    /// <summary>Writes the text as UTF-8 with no byte order mark, as <see cref="File.WriteAllText(string, string?)"/> does.</summary>
    public static void Write(string file, string text) =>
        // A name of its own for each save: a file that already has a name is somebody's (a copy kept by hand,
        // another ClearStart's save under way) and is never written over or removed.
        Write(file, text, file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");

    /// <summary>The same, with the name of the file beside it given: for the checks.</summary>
    internal static void Write(string file, string text, string beside)
    {
        // A symbolic link to a file kept elsewhere (settings shared between PCs) is written through: putting a file
        // in its place would break the link. So is a file in a folder that takes no second file.
        if (IsLink(file) || !Beside(beside, text))
        {
            File.WriteAllText(file, text);
            return;
        }

        try
        {
            File.Move(beside, file, overwrite: true);
        }
        catch (Exception ex) when (InPlaceAfter(ex))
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
        catch
        {
            // Not put in its place, and not to be written in place either (a full disk): the file stays as it was.
            Delete(beside);
            throw;
        }
    }

    /// <summary>
    /// Whether a save that met this error goes on to write the file in place. Not when the disk, or the user's share
    /// of it, is full: writing in place empties the good file first and would then fail the same way.
    /// </summary>
    internal static bool InPlaceAfter(Exception ex) =>
        ex is IOException or UnauthorizedAccessException && ex.HResult is not (DiskFull or HandleDiskFull or QuotaExceeded);

    /// <summary>
    /// Writes the text into a new file beside the one meant, or says false where no such file can be made: the
    /// folder takes none, or something already has the name. One that cannot be made or filled for want of room (a
    /// full disk) is the caller's to hear of: writing in place then would empty the good file first and could fail
    /// the same way.
    /// </summary>
    private static bool Beside(string beside, string text)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(beside, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (InPlaceAfter(ex))
        {
            return false;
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
        return true;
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
            // Left behind, a few kilobytes under a name of its own. It is only ever a file this save made.
        }
    }
}
