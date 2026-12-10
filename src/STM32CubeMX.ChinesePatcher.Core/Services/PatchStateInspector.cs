using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using STM32CubeMX.ChinesePatcher.Core.Abstractions;
using STM32CubeMX.ChinesePatcher.Core.Models;

namespace STM32CubeMX.ChinesePatcher.Core.Services;

public sealed class PatchStateInspector(IPayloadProvider payloadProvider)
{
    private readonly IPayloadProvider _payloadProvider = payloadProvider;

    public PatchInspection Inspect(CubeMxInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);

        try
        {
            var iniLines = File.ReadAllLines(installation.IniPath);
            return Inspect(installation, iniLines);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PatchInspection(
                LocalizationState.Damaged,
                $"读取汉化状态失败：{exception.Message}",
                false,
                false);
        }
    }

    internal PatchInspection Inspect(CubeMxInstallation installation, string[] iniLines)
    {
        var managed = InspectManaged(installation, iniLines);
        if (managed.State == LocalizationState.Conflict)
        {
            return managed;
        }

        var rootPath = installation.RootPath;
        var agentPath = LegacyAgentPath(rootPath);
        var lines = iniLines.Where(line => TargetsAgentPath(line, agentPath)).ToArray();
        if (lines.Length == 0)
        {
            return managed;
        }

        if (managed.State == LocalizationState.Damaged || managed.HasManagedIniLine)
        {
            return new PatchInspection(LocalizationState.Conflict,
                "验证版和发布版汉化配置冲突，已停止覆盖。", managed.HasManagedIniLine, false);
        }

        if (lines.Length == 1 && IsLegacyAgentLine(lines[0], rootPath)
            && HasLegacyPayload(agentPath))
        {
            return new PatchInspection(LocalizationState.LegacyInstalled,
                "已配置验证版汉化，可迁移到发布版。", false, false);
        }

        return new PatchInspection(LocalizationState.Conflict,
            "验证版汉化配置无法确认，已停止覆盖。", false, false);
    }

    private PatchInspection InspectManaged(CubeMxInstallation installation, string[] iniLines)
    {
        try
        {
            var managedLineCount = iniLines.Count(line => IsManagedAgentLine(line, installation.RootPath));
            var hasManagedLine = managedLineCount > 0;
            var agentPath = PatcherPaths.AgentPath(installation.RootPath);
            var hasUnsupportedManagedPathLine = iniLines.Any(line =>
                TargetsAgentPath(line, agentPath)
                && !IsManagedAgentLine(line, installation.RootPath));
            var dictionaryPath = PatcherPaths.DictionaryPath(installation.RootPath);
            var statePath = PatcherPaths.StatePath(installation.RootPath);
            var hasAnyPayload = File.Exists(agentPath) || File.Exists(dictionaryPath);
            var hasStateFile = File.Exists(statePath);
            var owned = hasManagedLine || IsOwnedState(
                statePath,
                installation.RootPath,
                agentPath,
                dictionaryPath);

            if (hasUnsupportedManagedPathLine)
            {
                return new PatchInspection(
                    LocalizationState.Conflict,
                    "检测到指向汉化目录但格式不受支持的启动项。",
                    false,
                    false);
            }

            if (managedLineCount > 1)
            {
                return new PatchInspection(
                    LocalizationState.Damaged,
                    "检测到重复的汉化启动项。",
                    true,
                    false);
            }

            if (!hasManagedLine && !hasAnyPayload)
            {
                if (hasStateFile && !owned)
                {
                    return new PatchInspection(
                        LocalizationState.Conflict,
                        "目标目录存在来源不明的汉化状态文件。",
                        false,
                        false);
                }

                return new PatchInspection(
                    LocalizationState.NotInstalled,
                    "所选目录尚未配置汉化。",
                    false,
                    false);
            }

            if (!File.Exists(agentPath) || !File.Exists(dictionaryPath))
            {
                return owned
                    ? new PatchInspection(
                        LocalizationState.Damaged,
                        "本工具管理的汉化文件不完整。",
                        hasManagedLine,
                        false)
                    : new PatchInspection(
                        LocalizationState.Conflict,
                        "目标目录存在来源不明且不完整的同名汉化文件。",
                        false,
                        false);
            }

            var payload = _payloadProvider.GetPayload();
            var agentMatches = HashFile(agentPath) == payload.AgentJarSha256;
            var dictionaryMatches = HashFile(dictionaryPath) == payload.DictionarySha256;
            var payloadMatches = agentMatches && dictionaryMatches;

            if (hasManagedLine && payloadMatches)
            {
                var currentLine = PatcherPaths.AgentLine(installation.RootPath);
                var hasCurrentLine = iniLines.Any(line => string.Equals(
                    line.Trim(), currentLine, StringComparison.OrdinalIgnoreCase));
                return new PatchInspection(
                    hasCurrentLine ? LocalizationState.Installed : LocalizationState.NeedsUpdate,
                    hasCurrentLine ? "当前版本已汉化。" : "已启用汉化，启动配置需要更新以支持包含空格的路径。",
                    true,
                    true);
            }

            if (!hasManagedLine && payloadMatches)
            {
                return new PatchInspection(
                    LocalizationState.NotInstalled,
                    "汉化已回退，载荷保留。",
                    false,
                    true);
            }

            return owned
                ? new PatchInspection(
                    LocalizationState.NeedsUpdate,
                    hasManagedLine ? "已启用汉化，载荷与当前工具版本不一致。" : "保留的汉化载荷与当前工具版本不一致。",
                    hasManagedLine,
                    false)
                : new PatchInspection(
                    LocalizationState.Conflict,
                    "目标目录存在来源不明的同名汉化文件。",
                    false,
                    false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PatchInspection(
                LocalizationState.Damaged,
                $"读取汉化状态失败：{exception.Message}",
                false,
                false);
        }
    }

    public static bool IsManagedAgentLine(string? line, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var value = line.Trim();
        var agentPath = PatcherPaths.AgentPath(rootPath);
        var dictionaryPath = PatcherPaths.DictionaryPath(rootPath);
        var legacyLine = $"-javaagent:{agentPath}={dictionaryPath}";
        var quotedLegacyLine = $"-javaagent:\"{agentPath}\"=\"{dictionaryPath}\"";
        return string.Equals(value, PatcherPaths.AgentLine(rootPath), StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, legacyLine, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, quotedLegacyLine, StringComparison.OrdinalIgnoreCase);
    }

    internal static string LegacyAgentLine(string rootPath) => $"-javaagent:\"{LegacyAgentPath(rootPath)}\"";

    internal static bool IsLegacyAgentLine(string line, string rootPath) =>
        string.Equals(line.Trim(), LegacyAgentLine(rootPath), StringComparison.OrdinalIgnoreCase);

    private static string LegacyAgentPath(string rootPath) =>
        Path.Combine(rootPath, "codex-zh-agent", PatcherPaths.AgentFileName);

    private static bool HasLegacyPayload(string agentPath)
    {
        var dictionary = new FileInfo(Path.Combine(Path.GetDirectoryName(agentPath)!, PatcherPaths.DictionaryFileName));
        if (!File.Exists(agentPath) || !dictionary.Exists || dictionary.Length == 0)
        {
            return false;
        }

        try
        {
            using var jar = ZipFile.OpenRead(agentPath);
            var manifest = jar.GetEntry("META-INF/MANIFEST.MF");
            if (manifest is null || manifest.Length > 16 * 1024)
            {
                return false;
            }

            const string mainClass = "com.codex.cubemx.zh.CubeMxZhCompatibilityAgent";
            using var reader = new StreamReader(manifest.Open());
            while (reader.ReadLine() is { Length: > 0 } line)
            {
                if (string.Equals(line, $"Premain-Class: {mainClass}", StringComparison.Ordinal))
                {
                    return jar.GetEntry(mainClass.Replace('.', '/') + ".class") is { Length: > 0 };
                }
            }

            return false;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TargetsAgentPath(string line, string expectedAgentPath)
    {
        line = line.Trim();
        if (!line.StartsWith("-javaagent:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = line["-javaagent:".Length..].TrimStart();
        var prefix = value.StartsWith('"') ? $"\"{expectedAgentPath}\"" : expectedAgentPath;
        return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && (value.Length == prefix.Length || value[prefix.Length] == '=');
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static bool IsOwnedState(
        string statePath,
        string rootPath,
        string agentPath,
        string dictionaryPath)
    {
        if (!File.Exists(statePath))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(statePath));
            if (!document.RootElement.TryGetProperty("formatVersion", out var formatVersionElement)
                || !formatVersionElement.TryGetInt32(out var formatVersion)
                || formatVersion != 1
                || !document.RootElement.TryGetProperty("installedBy", out var installedByElement)
                || !string.Equals(
                    installedByElement.GetString(),
                    "STM32CubeMX Chinese Patcher",
                    StringComparison.Ordinal)
                || !document.RootElement.TryGetProperty("cubeMxRoot", out var rootElement)
                || !document.RootElement.TryGetProperty("agentLine", out var agentLineElement)
                || !IsManagedAgentLine(agentLineElement.GetString(), rootPath)
                || !document.RootElement.TryGetProperty("agentJarSha256", out var agentHashElement)
                || !document.RootElement.TryGetProperty("dictionarySha256", out var dictionaryHashElement))
            {
                return false;
            }

            var stateRoot = rootElement.GetString();
            var agentHash = agentHashElement.GetString();
            var dictionaryHash = dictionaryHashElement.GetString();
            if (string.IsNullOrWhiteSpace(stateRoot)
                || !IsSha256(agentHash)
                || !IsSha256(dictionaryHash)
                || !string.Equals(
                    Path.GetFullPath(stateRoot),
                    Path.GetFullPath(rootPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return (!File.Exists(agentPath)
                    || string.Equals(HashFile(agentPath), agentHash, StringComparison.OrdinalIgnoreCase))
                && (!File.Exists(dictionaryPath)
                    || string.Equals(HashFile(dictionaryPath), dictionaryHash, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
