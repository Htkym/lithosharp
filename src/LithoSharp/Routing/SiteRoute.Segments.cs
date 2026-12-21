using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LithoSharp.Routing;

sealed partial class SiteRoute
{
    private static string EncodeSegment(string segment) =>
        Uri.EscapeDataString(segment).Replace("%40", "@");

    private static string DecodeSegment(string segment, string parameterName)
    {
        ValidatePercentEncoding(segment, parameterName);

        var bytes = new List<byte>(segment.Length);
        var literalStart = 0;
        for (var index = 0; index < segment.Length;)
        {
            if (segment[index] != '%')
            {
                index++;
                continue;
            }

            AppendUtf8(bytes, segment.AsSpan(literalStart, index - literalStart), parameterName);
            bytes.Add((byte)((HexValue(segment[index + 1]) << 4) | HexValue(segment[index + 2])));
            index += 3;
            literalStart = index;
        }

        AppendUtf8(bytes, segment.AsSpan(literalStart), parameterName);
        try
        {
            return StrictUtf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException exception)
        {
            throw new UriFormatException(
                $"The path segment '{segment}' contains invalid UTF-8 percent encoding.",
                exception);
        }
    }

    private static void AppendUtf8(List<byte> bytes, ReadOnlySpan<char> value, string parameterName)
    {
        if (value.Length == 0)
        {
            return;
        }

        try
        {
            bytes.AddRange(StrictUtf8.GetBytes(value.ToString()));
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("A site route contains an invalid Unicode sequence.", parameterName, exception);
        }
    }

    private static void ValidatePercentEncoding(string value, string parameterName)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '%')
            {
                continue;
            }

            if (index + 2 >= value.Length
                || HexValue(value[index + 1]) < 0
                || HexValue(value[index + 2]) < 0)
            {
                throw new UriFormatException(
                    $"The value for '{parameterName}' contains an invalid percent escape at index {index}.");
            }

            index += 2;
        }
    }

    private static string NormalizeAndValidateSegment(string segment, string parameterName)
    {
        var normalizedSegment = segment.Normalize(NormalizationForm.FormC);
        ValidateSegment(normalizedSegment, parameterName);
        return normalizedSegment;
    }

    private static void ValidateSegment(string segment, string parameterName)
    {
        if (segment is "." or "..")
        {
            throw new ArgumentException("A site route must not contain '.' or '..' path segments.", parameterName);
        }

        if (segment.EndsWith(" ", StringComparison.Ordinal) || segment.EndsWith(".", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The path segment '{segment}' must not end with a space or period.",
                parameterName);
        }

        foreach (var character in segment)
        {
            if (character < ' '
                || character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
                || char.IsControl(character))
            {
                throw new ArgumentException(
                    $"The path segment '{segment}' contains a platform-unsafe character.",
                    parameterName);
            }
        }

        var deviceName = segment.Split(DotSeparator, 2)[0];
        if (IsReservedDeviceName(deviceName))
        {
            throw new ArgumentException(
                $"The path segment '{segment}' uses a platform-reserved device name.",
                parameterName);
        }
    }

    private static bool IsReservedDeviceName(string value)
    {
        if (value.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || value.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || value.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || value.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || value.Equals("CLOCK$", StringComparison.OrdinalIgnoreCase)
            || value.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
            || value.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.Length == 4
            && (value.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
        {
            return value[3] is >= '0' and <= '9' or '¹' or '²' or '³';
        }

        return false;
    }

    private static string BuildPublicPath(string basePath, string routePath, bool trailingSlash)
    {
        var publicPath = $"{(basePath.Length == 0 ? "/" : basePath)}{routePath}";
        return trailingSlash && !publicPath.EndsWith("/", StringComparison.Ordinal) ? $"{publicPath}/" : publicPath;
    }

    private static bool LooksRooted(string value) =>
        value.Length != 0
        && (value[0] is '/' or '\\'
            || (value.Length >= 2 && (value[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z') && value[1] == ':')
            || value.IndexOf("://", StringComparison.Ordinal) >= 0);

    private static bool EndsWithSeparator(string value) => value[value.Length - 1] is '/' or '\\';

    private static bool IsOnlySeparators(string value)
    {
        foreach (var character in value)
        {
            if (character is not ('/' or '\\'))
            {
                return false;
            }
        }

        return value.Length != 0;
    }

    private static int HexValue(char value) =>
        value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'A' and <= 'F' => value - 'A' + 10,
            >= 'a' and <= 'f' => value - 'a' + 10,
            _ => -1,
        };

    private readonly struct NormalizedPath
    {
        public NormalizedPath(string encodedPath, string outputPath)
        {
            EncodedPath = encodedPath;
            OutputPath = outputPath;
        }
        public string EncodedPath { get; }
        public string OutputPath { get; }
        public static NormalizedPath Empty { get; } = new("", "");
    }
}
