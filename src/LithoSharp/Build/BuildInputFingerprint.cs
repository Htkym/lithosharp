using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LithoSharp.Build;

internal static class BuildInputFingerprint
{
    private const uint FileNameNormalized = 0;

    public static string FromFile(string path)
    {
        using var stream = OpenRead(path);
        EnsureRegularFile(stream.SafeFileHandle, path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static string FromContainedFile(string inputRoot, string relativePath)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inputRoot));
        var fullPath = Path.GetFullPath(Path.Combine(
            fullRoot,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));
        using var stream = OpenVerifiedContainedRead(fullRoot, fullPath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static FileStream OpenVerifiedContainedRead(
        string inputRoot,
        string path,
        bool asynchronous = false,
        FileShare share = FileShare.Read)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inputRoot));
        var fullPath = Path.GetFullPath(path);
        SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(
            fullRoot,
            fullPath);

        var stream = OpenRead(fullPath, asynchronous, share);
        var verified = false;
        try
        {
            VerifyOpenedContainedFile(fullRoot, fullPath, stream.SafeFileHandle);
            verified = true;
            return stream;
        }
        finally
        {
            if (!verified)
            {
                stream.Dispose();
            }
        }
    }

    internal static void VerifyOpenedContainedFile(string root, string expectedPath, SafeFileHandle handle)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(expectedPath);
        EnsureRegularFile(handle, fullPath);
        EnsureContainedFinalPath(
            SiteFiles.NormalizePathComparisonIdentity(fullRoot),
            SiteFiles.NormalizePathComparisonIdentity(fullPath),
            GetFinalPath(handle));
    }

    private static FileStream OpenRead(string path, bool asynchronous = false, FileShare share = FileShare.Read) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            share,
            bufferSize: asynchronous ? 4096 : 81920,
            FileOptions.SequentialScan
                | (asynchronous ? FileOptions.Asynchronous : FileOptions.None));

    private static void EnsureRegularFile(SafeFileHandle handle, string path)
    {
        var attributes = File.GetAttributes(handle);
        if ((attributes
             & (FileAttributes.Directory
                | FileAttributes.Device
                | FileAttributes.ReparsePoint)) != 0)
        {
            throw new InvalidOperationException(
                $"Declared file dependency '{path}' is not a regular file.");
        }

        _ = RandomAccess.GetLength(handle);
    }

    private static void EnsureContainedFinalPath(
        string root,
        string expectedPath,
        string finalPath)
    {
        var fullFinalPath = Path.GetFullPath(finalPath);
        var relativePath = Path.GetRelativePath(root, fullFinalPath);
        if (Path.IsPathRooted(relativePath)
            || relativePath == ".."
            || relativePath.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal)
            || relativePath.StartsWith(
                $"..{Path.AltDirectorySeparatorChar}",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Opened dependency path '{fullFinalPath}' escapes input root '{root}'.");
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(fullFinalPath, expectedPath, comparison))
        {
            throw new InvalidOperationException(
                $"Opened dependency path '{fullFinalPath}' does not match requested path '{expectedPath}'.");
        }
    }

    private static string GetFinalPath(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            return GetWindowsFinalPath(handle);
        }

        if (OperatingSystem.IsMacOS())
        {
            const int getPath = 50;
            var buffer = new byte[1024]; // Darwin MAXPATHLEN includes the terminator.
            // Apple's ARM64 ABI passes variadic arguments on the stack after x0-x7.
            var result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? GetMacPathArm64(handle, getPath, 0, 0, 0, 0, 0, 0, buffer)
                : GetMacPath(handle, getPath, buffer);
            if (result == -1)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var length = Array.IndexOf(buffer, (byte)0);
            if (length <= 0)
                throw new IOException("The opened dependency handle returned an invalid path.");
            return Encoding.UTF8.GetString(buffer, 0, length);
        }

        if (OperatingSystem.IsLinux())
        {
            var descriptorPath = $"/proc/self/fd/{handle.DangerousGetHandle().ToInt64()}";
            return File.ResolveLinkTarget(descriptorPath, returnFinalTarget: true)?.FullName
                ?? throw new IOException(
                    $"Could not resolve the opened dependency handle '{descriptorPath}'.");
        }

        throw new PlatformNotSupportedException(
            "Validating an opened dependency's final path is supported on Windows, Linux, and macOS.");
    }

    [SupportedOSPlatform("windows")]
    private static string GetWindowsFinalPath(SafeFileHandle handle)
    {
        var capacity = 512;
        while (true)
        {
            var buffer = new StringBuilder(capacity);
            var length = GetFinalPathNameByHandle(
                handle,
                buffer,
                (uint)buffer.Capacity,
                FileNameNormalized);
            if (length == 0)
            {
                var error = new Win32Exception(Marshal.GetLastPInvokeError());
                throw error.NativeErrorCode switch
                {
                    2 => new FileNotFoundException(error.Message, error),
                    3 => new DirectoryNotFoundException(error.Message, error),
                    _ => error
                };
            }

            if (length < buffer.Capacity)
            {
                return NormalizeWindowsDevicePath(buffer.ToString());
            }

            capacity = checked((int)length + 1);
        }
    }

    private static string NormalizeWindowsDevicePath(string path)
    {
        const string devicePrefix = @"\\?\";
        const string uncPrefix = @"\\?\UNC\";
        if (path.StartsWith(uncPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[uncPrefix.Length..];
        }

        return path.StartsWith(devicePrefix, StringComparison.OrdinalIgnoreCase)
            ? path[devicePrefix.Length..]
            : path;
    }

    [DllImport(
        "kernel32.dll",
        EntryPoint = "GetFinalPathNameByHandleW",
        SetLastError = true,
        CharSet = CharSet.Unicode)]
    [SupportedOSPlatform("windows")]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle file,
        StringBuilder path,
        uint pathLength,
        uint flags);

    [DllImport("libSystem.B.dylib", EntryPoint = "fcntl", SetLastError = true)]
    [SupportedOSPlatform("macos")]
    private static extern int GetMacPath(SafeFileHandle file, int command, [Out] byte[] path);

    [DllImport("libSystem.B.dylib", EntryPoint = "fcntl", SetLastError = true)]
    [SupportedOSPlatform("macos")]
    private static extern int GetMacPathArm64(SafeFileHandle file, int command,
        nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, [Out] byte[] path);
}
