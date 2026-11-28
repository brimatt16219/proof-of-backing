using Pob.Core;

namespace Pob.Publisher;

/// <summary>File writes that never overwrite published data by accident.</summary>
internal static class SafeFiles
{
    /// <summary>Fails when any of the paths exists.</summary>
    public static void RequireNew(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                throw new PobException(ErrorCodes.PublishExists, $"{path} already exists. Published files are never overwritten.");
            }
        }
    }

    /// <summary>Creates a file that must not exist. With <paramref name="ownerOnly"/> it gets mode 600 on Unix.</summary>
    public static void Create(string path, ReadOnlySpan<byte> content, bool ownerOnly = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (ownerOnly && !OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using var stream = new FileStream(path, options);
        stream.Write(content);
    }

    /// <summary>Replaces a file in one step, so readers never see half of it.</summary>
    public static void Replace(string path, ReadOnlySpan<byte> content)
    {
        var temporary = path + ".tmp";
        if (File.Exists(temporary))
        {
            File.Delete(temporary);
        }
        Create(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }
}
