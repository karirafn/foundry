using Microsoft.Extensions.Logging;

namespace Foundry.WebApi.Access;

/// <summary>
/// Reads the Access Key from its file, or generates it there on first start. The key itself is never logged; only the
/// file's path is, so the operator knows where to look.
/// </summary>
internal sealed partial class AccessKeyStore(FileInfo file, ILogger<AccessKeyStore> logger)
{
    public static FileInfo FileUnder(string contentRootPath) =>
        new(Path.Combine(contentRootPath, "data", "access-key"));

    public AccessKey LoadOrCreate()
    {
        if (!File.Exists(file.FullName) && TryCreate(out AccessKey? created))
        {
            LogCreated(logger, file.FullName);
            return created;
        }

        AccessKey read = Read();
        LogRead(logger, file.FullName);
        return read;
    }

    /// <summary>
    /// Writes the key to a temporary file first and moves it into place without overwriting, so a second host starting
    /// on the same data directory either wins or reads the complete file the winner moved there, never a partial one.
    /// </summary>
    private bool TryCreate([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AccessKey? created)
    {
        string directory = Path.GetDirectoryName(file.FullName)!;
        Directory.CreateDirectory(directory);

        AccessKey key = AccessKey.Generate();
        string temporary = Path.Combine(directory, $".{file.Name}.{Guid.NewGuid():N}.tmp");
        try
        {
            WriteOwnerOnly(temporary, key.Value);
            File.Move(temporary, file.FullName, overwrite: false);
            created = key;
            return true;
        }
        catch (IOException) when (File.Exists(file.FullName) || Directory.Exists(file.FullName))
        {
            created = null;
            return false;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void WriteOwnerOnly(string path, string content)
    {
        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using StreamWriter writer = new(path, options);
        writer.Write(content);
    }

    private AccessKey Read()
    {
        string content;
        try
        {
            content = File.ReadAllText(file.FullName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"The access key file {file.FullName} could not be read: {exception.Message}",
                exception);
        }

        if (!AccessKey.TryParse(content, out AccessKey? key))
        {
            throw new InvalidOperationException(
                $"The access key file {file.FullName} must hold a key of at least {AccessKey.MinimumLength} characters. " +
                "Delete the file and restart Foundry to generate a new key.");
        }

        return key;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Generated the access key in {Path}")]
    private static partial void LogCreated(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Read the access key from {Path}")]
    private static partial void LogRead(ILogger logger, string path);
}
