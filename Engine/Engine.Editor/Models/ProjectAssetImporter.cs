namespace Engine.Editor.Models;

internal static class ProjectAssetImporter
{
    public static string Import(string sourcePath, string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        if (!Path.IsPathFullyQualified(sourcePath))
            throw new ArgumentException("The source path must be absolute.", nameof(sourcePath));
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        if (!Directory.Exists(destination))
            throw new DirectoryNotFoundException($"Destination directory does not exist: {destination}");
        RejectLinks(destination);
        FileAttributes attributes = File.GetAttributes(source);
        RejectLinks(source);
        bool isDirectory = (attributes & FileAttributes.Directory) != 0;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (isDirectory && (destination.Equals(source, comparison) || destination.StartsWith(source + Path.DirectorySeparatorChar, comparison)))
            throw new IOException("Cannot copy a directory into itself or one of its descendants.");
        string name = Path.GetFileName(source);
        if (string.IsNullOrEmpty(name))
            throw new IOException("Cannot import a filesystem root.");
        if (!isDirectory)
            return CopyFile(source, destination, name);

        string temporary = Path.Combine(destination, $".import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporary);
        try
        {
            CopyDirectory(source, temporary);
            for (int index = 0; ; index++)
            {
                string target = Path.Combine(destination, UniqueName(name, index, true));
                try
                {
                    Directory.Move(temporary, target);
                    return target;
                }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target))
                {
                }
                catch (UnauthorizedAccessException) when (File.Exists(target) || Directory.Exists(target))
                {
                }
            }
        }
        finally
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, true);
        }
    }

    private static string CopyFile(string source, string destination, string name)
    {
        for (int index = 0; ; index++)
        {
            string target = Path.Combine(destination, UniqueName(name, index, false));
            FileStream output;
            try
            {
                output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target))
            {
                continue;
            }
            catch (UnauthorizedAccessException) when (Directory.Exists(target))
            {
                continue;
            }
            try
            {
                using (output)
                using (FileStream input = File.OpenRead(source))
                    input.CopyTo(output);
                return target;
            }
            catch
            {
                File.Delete(target);
                throw;
            }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(source))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Cannot import a symbolic link or junction: {entry}");
            string target = Path.Combine(destination, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0)
            {
                Directory.CreateDirectory(target);
                CopyDirectory(entry, target);
            }
            else
                File.Copy(entry, target, false);
        }
    }

    private static void RejectLinks(string path)
    {
        string? current = path;
        while (current is not null)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Cannot import through a symbolic link or junction: {current}");
            current = Path.GetDirectoryName(current);
        }
    }

    private static string UniqueName(string name, int index, bool isDirectory)
    {
        if (index == 0)
            return name;
        string extension = isDirectory ? string.Empty : Path.GetExtension(name);
        return $"{name[..(name.Length - extension.Length)]} ({index}){extension}";
    }
}
