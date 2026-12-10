using System.IO;

namespace STM32CubeMX.ChinesePatcher.Services;

public sealed class InstallationPreference(string? filePath = null)
{
    private readonly string _filePath = filePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "STM32CubeMX-Chinese-Patcher",
        "selected-installation.txt");

    public string? Read()
    {
        try
        {
            var path = File.ReadAllText(_filePath).Trim();
            return Path.IsPathFullyQualified(path) ? path : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("WARN", $"无法读取上次选择的安装目录：{exception.Message}");
            return null;
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("WARN", $"无法记住所选安装目录：{exception.Message}");
        }
    }
}
