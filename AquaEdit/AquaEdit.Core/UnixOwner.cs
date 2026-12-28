using System.Runtime.InteropServices;

namespace AquaEdit.Core;

/// <summary>Reads and sets the owner of a file on Linux and macOS, which .NET has no API for.</summary>
internal static unsafe partial class UnixOwner
{
    /// <summary>
    /// Gives a file the owner and group of another one. Returns false if that is not allowed.
    /// Does nothing if the owner cannot be read on this system.
    /// </summary>
    public static bool TryCopy(string from, string to)
    {
        try
        {
            return Get(from) is not { } wanted || Get(to) == wanted || ChangeOwner(to, wanted.User, wanted.Group) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }

    private static (uint User, uint Group)? Get(string path)
    {
        // Larger than either structure. The offsets below are the same on every processor type.
        var buffer = stackalloc byte[512];
        if (OperatingSystem.IsLinux())
        {
            const int CurrentFolder = -100, UserAndGroup = 0x18;
            return LinuxStatus(CurrentFolder, path, 0, UserAndGroup, buffer) == 0
                ? (*(uint*)(buffer + 20), *(uint*)(buffer + 24))
                : null;
        }

        if (OperatingSystem.IsMacOS())
        {
            var result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? MacStatusX64(path, buffer) : MacStatus(path, buffer);
            return result == 0 ? (*(uint*)(buffer + 16), *(uint*)(buffer + 20)) : null;
        }

        return null;
    }

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxStatus(int folder, string path, int flags, uint mask, byte* buffer);

    [LibraryImport("libc", EntryPoint = "stat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MacStatus(string path, byte* buffer);

    [LibraryImport("libc", EntryPoint = "stat$INODE64", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MacStatusX64(string path, byte* buffer);

    [LibraryImport("libc", EntryPoint = "chown", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ChangeOwner(string path, uint user, uint group);
}
