using Windows.Win32;
using Windows.Win32.Foundation;

namespace DZA.Platform.Win32.Shell;

public static unsafe class FileLinks
{
    /// <summary>
    /// Stages <paramref name="sourceDirectory"/> under <paramref name="targetDirectory"/> using NTFS hard links (no extra
    /// disk space, and the files survive when the installer later deletes the originals); falls back to copying.
    /// </summary>
    public static int StageDirectory(string sourceDirectory, string targetDirectory)
    {
        var count = 0;
        Directory.CreateDirectory(targetDirectory);
        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDirectory, file);
            var dest = Path.Combine(targetDirectory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (File.Exists(dest))
            {
                continue;
            }
            bool linked;
            fixed (char* d = dest)
            fixed (char* f = file)
            {
                linked = PInvoke.CreateHardLink(new PCWSTR(d), new PCWSTR(f), null);
            }
            if (!linked)
            {
                File.Copy(file, dest);
            }
            count++;
        }
        return count;
    }
}
