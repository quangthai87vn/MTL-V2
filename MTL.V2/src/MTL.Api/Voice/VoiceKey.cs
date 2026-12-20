using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;

namespace MTL.Api.Voice;

public sealed partial class VoiceService
{
    // Only ciphertext lives in this volume. Data Protection keys use a separate volume.
    string SecretDirectory => config["Voice:SecretsPath"] ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MTL.V2","Voice");
    string SecretPath => Path.Combine(SecretDirectory, Company.ToString("N")+".protected");
    IDataProtector SecretProtector => keys.CreateProtector("MTL.Voice.OpenAI.v1",Company.ToString("N"));
    public bool HasServerKey => !string.IsNullOrWhiteSpace(config["OPENAI_API_KEY"]);
    public bool HasSavedKey => File.Exists(SecretPath);
    public bool HasKey => HasSavedKey || HasServerKey;

    string CurrentKey()
    {
        try
        {
            return SecretProtector.Unprotect(File.ReadAllText(SecretPath));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (HasServerKey) return config["OPENAI_API_KEY"]!.Trim();
            throw new VoiceError("Chưa có khóa OpenAI. Vào Cấu hình → MTL AI Assistant để thêm khóa.");
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or FormatException)
        {
            throw new VoiceError("Không đọc được khóa đã lưu. Kiểm tra bộ khóa bảo vệ hoặc thay khóa OpenAI.");
        }
    }

    public async Task SaveKey(string? input,CancellationToken ct)
    {
        var candidate=input?.Trim();
        if (candidate is null || !Regex.IsMatch(candidate,@"\Ask-[a-zA-Z0-9_.-]{16,509}\z"))
            throw new VoiceError("Dán khóa bí mật OpenAI bắt đầu bằng sk-.");

        // Authenticate the candidate before replacing a working key. No paid generation.
        var response=await Call("models",null,false,ct,candidate);
        if (response.ValueKind!=System.Text.Json.JsonValueKind.Object ||
            !response.TryGetProperty("data",out var models) || models.ValueKind!=System.Text.Json.JsonValueKind.Array ||
            models.GetArrayLength()==0)
            throw new VoiceError("Không đọc được danh sách model. Kiểm tra quyền đọc model của khóa.");

        var path=SecretPath;
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(SecretDirectory);
            else Directory.CreateDirectory(SecretDirectory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            await File.WriteAllTextAsync(temp,SecretProtector.Protect(candidate),ct);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            ct.ThrowIfCancellationRequested();
            File.Move(temp,path,true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new VoiceError("Không lưu được khóa. Kiểm tra quyền ghi thư mục bảo mật trên máy chủ.");
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public void DeleteKey()
    {
        try { File.Delete(SecretPath); }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new VoiceError("Không thể gỡ khóa đã lưu. Kiểm tra quyền trên máy chủ.");
        }
    }
}
