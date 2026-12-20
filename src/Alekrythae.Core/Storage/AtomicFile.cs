using System;
using System.IO;
using System.Text;

namespace AlekrythaeCore.Storage;

internal static class AtomicFile
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static void WriteText(string destination, string content) => WriteBytes(destination, Utf8.GetBytes(content));

    public static void WriteBytes(string destination, byte[] content)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); } catch { }
        }
    }
}
