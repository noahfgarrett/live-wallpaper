using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Vortice.D3DCompiler;

namespace LiveWallpaper.Rendering;

public static partial class ShaderCompiler
{
    private const string ResourcePrefix = "LiveWallpaper.Rendering.Shaders.";

    public static ReadOnlyMemory<byte> Compile(string resourceName, string entryPoint, string profile)
    {
        var source = ResolveIncludes(ReadResource(resourceName), resourceName);
        return Compiler.Compile(source, entryPoint, resourceName, profile, ShaderFlags.OptimizationLevel3);
    }

    /// <summary>
    /// Replaces each <c>#include "Name.hlsli"</c> line with that embedded shader resource, so shaders share code
    /// without a file system. <c>#line</c> directives keep compiler messages pointing at the right file and line.
    /// One level deep: an included file may not include another.
    /// </summary>
    /// <exception cref="InvalidOperationException">An included resource is missing or includes another file.</exception>
    public static string ResolveIncludes(string source, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!IncludeLine().IsMatch(source))
        {
            return source;
        }
        var lines = source.Split('\n');
        var builder = new StringBuilder(source.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var match = IncludeLine().Match(lines[i]);
            if (!match.Success)
            {
                builder.Append(lines[i]).Append('\n');
                continue;
            }
            var name = match.Groups[1].Value;
            var included = ReadResource(name);
            if (IncludeLine().IsMatch(included))
            {
                throw new InvalidOperationException($"Shader include '{name}' includes another file; only one level is supported.");
            }
            builder.Append("#line 1 \"").Append(name).Append("\"\n")
                .Append(included).Append('\n')
                .Append("#line ").Append(i + 2).Append(" \"").Append(sourceName).Append("\"\n");
        }
        return builder.ToString();
    }

    private static string ReadResource(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourcePrefix + resourceName)
            ?? throw new InvalidOperationException($"Shader resource '{resourceName}' is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex("""^[ \t]*#[ \t]*include[ \t]+"([^"]+)"[ \t\r]*$""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex IncludeLine();
}
