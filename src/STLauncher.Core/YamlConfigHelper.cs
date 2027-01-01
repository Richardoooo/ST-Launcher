using System.Text.RegularExpressions;

namespace STLauncher.Core;

public sealed class ParsedStConfig
{
    public string RawDataRoot { get; set; } = "./data";
    public string DataRoot { get; set; } = string.Empty;
    public int Port { get; set; } = 8000;
    public bool Listen { get; set; }
    public bool ExtensionsEnabled { get; set; } = true;
    public bool DisableCsrfProtection { get; set; }
    public string RawText { get; set; } = string.Empty;
}

public static partial class YamlConfigHelper
{
    public static ParsedStConfig? Parse(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        var text = File.ReadAllText(filePath);
        var dataRootMatch = DataRootRegex().Match(text);
        var portMatch = PortRegex().Match(text);
        var listenMatch = ListenRegex().Match(text);
        var csrfMatch = DisableCsrfRegex().Match(text);
        var extBlockMatch = ExtBlockRegex().Match(text);

        var extensionsEnabled = true;
        if (extBlockMatch.Success)
        {
            var enMatch = EnabledRegex().Match(extBlockMatch.Groups[1].Value);
            if (enMatch.Success)
                extensionsEnabled = enMatch.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        var rawDataRoot = dataRootMatch.Success ? StripQuotes(dataRootMatch.Groups[1].Value.Trim()) : "./data";
        var baseDir = Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? ".";
        var resolvedDataRoot = Path.IsPathRooted(rawDataRoot)
            ? Path.GetFullPath(rawDataRoot)
            : Path.GetFullPath(Path.Combine(baseDir, rawDataRoot));

        return new ParsedStConfig
        {
            RawDataRoot = rawDataRoot,
            DataRoot = resolvedDataRoot,
            Port = portMatch.Success && int.TryParse(portMatch.Groups[1].Value, out var p) ? p : 8000,
            Listen = listenMatch.Success && listenMatch.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase),
            ExtensionsEnabled = extensionsEnabled,
            DisableCsrfProtection = csrfMatch.Success && csrfMatch.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase),
            RawText = text,
        };
    }

    public static string Patch(string rawText, string? dataRoot = null, int? port = null, bool? listen = null, bool? extensionsEnabled = null, bool? disableCsrfProtection = null)
    {
        var eol = rawText.Contains("\r\n") ? "\r\n" : "\n";
        var output = rawText;

        if (dataRoot is not null)
        {
            var norm = dataRoot.Replace('\\', '/');
            output = DataRootRegex().IsMatch(output)
                ? DataRootRegex().Replace(output, $"dataRoot: {norm}", 1)
                : $"dataRoot: {norm}{eol}{output}";
        }

        if (port.HasValue)
        {
            if (port.Value < 1 || port.Value > 65535)
                throw new ArgumentOutOfRangeException(nameof(port), $"端口非法: {port.Value}");
            output = PortRegex().IsMatch(output)
                ? PortRegex().Replace(output, $"port: {port.Value}", 1)
                : $"port: {port.Value}{eol}{output}";
        }

        if (listen.HasValue)
        {
            var v = listen.Value ? "true" : "false";
            output = ListenRegex().IsMatch(output)
                ? ListenRegex().Replace(output, $"listen: {v}", 1)
                : $"listen: {v}{eol}{output}";
        }

        if (disableCsrfProtection.HasValue)
        {
            var v = disableCsrfProtection.Value ? "true" : "false";
            if (DisableCsrfRegex().IsMatch(output))
            {
                output = DisableCsrfRegex().Replace(output, $"disableCsrfProtection: {v}", 1);
            }
            else
            {
                var sep = output.EndsWith('\n') ? string.Empty : eol;
                output += $"{sep}disableCsrfProtection: {v}{eol}";
            }
        }

        if (extensionsEnabled.HasValue)
        {
            var v = extensionsEnabled.Value ? "true" : "false";
            if (ExtBlockRegex().IsMatch(output))
            {
                output = ExtBlockRegex().Replace(output, m =>
                {
                    var header = m.Value[..(m.Value.Length - m.Groups[1].Value.Length)];
                    var body = m.Groups[1].Value;
                    if (EnabledRegex().IsMatch(body))
                    {
                        body = EnabledRegex().Replace(body, em => $"{em.Groups[1].Value}enabled: {v}", 1);
                        return header + body;
                    }
                    return $"{header}  enabled: {v}{eol}{body}";
                }, 1);
            }
            else
            {
                output += $"{eol}extensions:{eol}  enabled: {v}{eol}";
            }
        }

        return output;
    }

    private static string StripQuotes(string s)
    {
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1];
        return s;
    }

    [GeneratedRegex(@"^dataRoot:[ \t]*(.+?)[ \t]*(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex DataRootRegex();

    [GeneratedRegex(@"^port:[ \t]*(\d+)[ \t]*(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex PortRegex();

    [GeneratedRegex(@"^listen:[ \t]*(true|false)[ \t]*(?=\r?$)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex ListenRegex();

    [GeneratedRegex(@"^disableCsrfProtection:[ \t]*(true|false)[ \t]*(?=\r?$)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex DisableCsrfRegex();

    [GeneratedRegex(@"^extensions:[ \t]*\r?\n((?:[ \t]+.*\r?\n?)*)", RegexOptions.Multiline)]
    private static partial Regex ExtBlockRegex();

    [GeneratedRegex(@"^([ \t]+)enabled:[ \t]*(true|false)[ \t]*(?=\r?$)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex EnabledRegex();
}
