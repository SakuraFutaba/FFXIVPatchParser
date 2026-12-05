using System.Net;
using System.Net.Http.Headers;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FFXIVPatchParser;

public sealed record ArchivedClientExe(string Version, string FileName, long Size, string BlobSha);
public sealed record OfficialClientExe(string Version, string DataVersion, int CdnBuild, long Size, Uri Uri, string? Md5);

public static class PatchExeSources
{
    public const string ArchivePage = "https://github.com/decorwdyun/FFXIV-EntryPoint-Archive/tree/master/CN";
    private const string ArchiveTree = "https://api.github.com/repos/decorwdyun/FFXIV-EntryPoint-Archive/git/trees/master?recursive=1";
    private const string ArchiveRaw = "https://raw.githubusercontent.com/decorwdyun/FFXIV-EntryPoint-Archive/master/CN/";
    private const string FullManifest = "https://v3launcher.jijiagames.com/v3launcher/build/100001900/8847/client-all-files-list/client_all_files_list.dat";
    private const string Product = "zone100001900_8847_v3";
    private const long MaxExeSize = 200 * 1024 * 1024;
    private const string ClientExe = @"game\ffxiv_dx11.exe";

    public static async Task<IReadOnlyList<ArchivedClientExe>> ReadArchiveAsync(CancellationToken token)
    {
        using var response = JsonDocument.Parse(await Workspace.Http.GetStringAsync(ArchiveTree, token));
        return response.RootElement.GetProperty("tree").EnumerateArray().Select(row =>
        {
            var path = row.GetProperty("path").GetString() ?? "";
            var match = Regex.Match(path, @"^CN/ffxiv_dx11_CN_(\d+\.\d+(?:[a-z]+\d*)?)\.exe$");
            return match.Success && row.GetProperty("type").GetString() == "blob"
                ? new ArchivedClientExe(match.Groups[1].Value, Path.GetFileName(path), row.GetProperty("size").GetInt64(), row.GetProperty("sha").GetString()!)
                : null;
        }).OfType<ArchivedClientExe>().OrderByDescending(row =>
            Version.Parse(Regex.Match(row.Version, @"^\d+\.\d+").Value)).ThenByDescending(row => row.Version, StringComparer.Ordinal).ToArray();
    }

    public static Task<string> DownloadArchiveAsync(ArchivedClientExe entry, IProgress<string>? progress, CancellationToken token)
    {
        if (!Regex.IsMatch(entry.FileName, @"^ffxiv_dx11_CN_\d+\.\d+(?:[a-z]+\d*)?\.exe$") ||
            !Regex.IsMatch(entry.BlobSha, @"\A[0-9a-fA-F]{40}\z"))
            throw new InvalidDataException("归档 EXE 的文件名或 Git 校验值无效。");
        var path = Path.Combine(Workspace.Temp, "client-exes", "archive", entry.BlobSha, entry.FileName);
        return DownloadAsync(path, () => new Uri(ArchiveRaw + entry.FileName), entry.Size,
            async (file, cancel) => (await GitBlobHashAsync(file, entry.Size, cancel)).Equals(entry.BlobSha, StringComparison.OrdinalIgnoreCase),
            progress, token);
    }

    public static async Task<OfficialClientExe> FindOfficialAsync(string? dataVersion, int? cdnBuild, CancellationToken token)
    {
        string manifest = await Workspace.Http.GetStringAsync(FullManifest, token);
        string[] lines = manifest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string[] header = lines.FirstOrDefault()?.Split('|') ?? [];
        if (header is not [var rootText, "100001900", var listedVersion] ||
            !Uri.TryCreate(rootText, UriKind.Absolute, out var root) || root.Scheme != "https" ||
            root.Host != "ff14.jijiagames.com" || !Regex.IsMatch(root.AbsolutePath, @"^/v3client/build/100001900/8847/apppc/\d+$") ||
            !int.TryParse(root.Segments[^1], out int listedBuild))
            throw new InvalidDataException("官方全量清单未提供可识别的国服 CDN 目录。");
        var version = dataVersion ?? listedVersion;
        var build = cdnBuild ?? listedBuild;
        if (!Regex.IsMatch(version, @"\A\d+\.\d+\.\d+\.\d+\z") || build < 1)
            throw new InvalidDataException("请输入四段数据版本和正整数 CDN 目录号。");
        string baseUrl = $"{root.GetLeftPart(UriPartial.Authority)}{root.AbsolutePath[..root.AbsolutePath.LastIndexOf('/')]}/{build}";
        Uri exeUri = ObjectUri(baseUrl, version, ClientExe);
        string metadata = await ReadMarkerAsync(ObjectUri(baseUrl, version, @"game\LocalVersion3.xml"), token);
        int start = metadata.IndexOf('{'), end = metadata.LastIndexOf('}');
        if (start < 0 || end < start) throw new InvalidDataException("目标目录的 LocalVersion3.xml 缺少版本信息。");
        using var json = JsonDocument.Parse(metadata[start..(end + 1)]);
        var item = json.RootElement;
        if (item.GetProperty("product_name").GetString() != Product || item.GetProperty("version").GetProperty("v").GetString() != version)
            throw new InvalidDataException("目录返回的区服或数据版本与输入不一致。");
        string view = item.GetProperty("version").GetProperty("view").GetString() ?? "";
        string gameBuild = (await ReadMarkerAsync(ObjectUri(baseUrl, version, @"game\ffxivgame.ver"), token)).Trim();
        if (!Regex.IsMatch(gameBuild, @"\A\d{4}(?:\.\d+){4}\z") || !view.StartsWith(gameBuild + "_", StringComparison.Ordinal))
            throw new InvalidDataException("两个官方版本文件的游戏构建号不一致。");

        using var request = new HttpRequestMessage(HttpMethod.Get, PatchCatalog.Sign(exeUri.AbsoluteUri));
        request.Headers.Range = new RangeHeaderValue(0, 63);
        using var response = await Workspace.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { From: 0, To: 63, Length: long size } ||
            size is < 64 or > MaxExeSize)
            throw new InvalidDataException("目标 EXE 没有返回有效的分段大小。");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        byte[] signature = new byte[64];
        await stream.ReadExactlyAsync(signature, token);
        if (signature[0] != 'M' || signature[1] != 'Z') throw new InvalidDataException("目标文件缺少 EXE 文件头。");

        string? md5 = null;
        if (version == listedVersion && build == listedBuild)
        {
            var fields = lines.Skip(1).Select(line => line.Split('|')).FirstOrDefault(parts =>
                parts.Length == 3 && parts[0] == ClientExe);
            if (fields == null || !long.TryParse(fields[1], out var expectedSize) || expectedSize != size ||
                !Regex.IsMatch(fields[2], @"\A[0-9a-fA-F]{32}\z"))
                throw new InvalidDataException("官方全量清单和 EXE 分段大小不一致，或缺少完整性校验值。");
            md5 = fields[2];
        }
        return new(view, version, build, size, exeUri, md5);
    }

    public static Task<string> DownloadOfficialAsync(OfficialClientExe entry, IProgress<string>? progress, CancellationToken token)
    {
        var path = Path.Combine(Workspace.Temp, "client-exes", "official", $"{entry.DataVersion}-{entry.CdnBuild}", "ffxiv_dx11.exe");
        return DownloadAsync(path, () => PatchCatalog.Sign(entry.Uri.AbsoluteUri), entry.Size,
            (file, cancel) => entry.Md5 is { } digest ? Workspace.Matches(file, entry.Size, digest, cancel) : Task.FromResult(true),
            progress, token);
    }

    private static Uri ObjectUri(string baseUrl, string version, string gamePath)
    {
        string hash = Convert.ToHexString(MD5.HashData(Encoding.Unicode.GetBytes($"100001900_{version}_{gamePath}")));
        return new Uri($"{baseUrl}/game/{hash}");
    }

    private static async Task<string> ReadMarkerAsync(Uri uri, CancellationToken token)
    {
        using var response = await Workspace.Http.GetAsync(PatchCatalog.Sign(uri.AbsoluteUri), HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is not (> 0 and <= 4096))
            throw new InvalidDataException($"目标目录未返回版本文件（HTTP {(int)response.StatusCode}）。");
        return await response.Content.ReadAsStringAsync(token);
    }

    private static async Task<string> GitBlobHashAsync(string file, long size, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes($"blob {size}\0"));
        await using var stream = File.OpenRead(file);
        byte[] bytes = new byte[128 * 1024];
        int read;
        while ((read = await stream.ReadAsync(bytes, token)) != 0)
            hash.AppendData(bytes, 0, read);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<string> DownloadAsync(string path, Func<Uri> requestUri, long size,
        Func<string, CancellationToken, Task<bool>> verify, IProgress<string>? progress, CancellationToken token)
    {
        if (size is < 64 or > MaxExeSize) throw new InvalidDataException("EXE 大小超出可处理范围。");
        if (File.Exists(path) && new FileInfo(path).Length == size && IsX64Exe(path) && await verify(path, token))
            return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.partial";
        try
        {
            using var response = await Workspace.Http.GetAsync(requestUri(), HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode) throw new InvalidDataException($"无法下载 EXE（HTTP {(int)response.StatusCode}）。");
            if (response.Content.Headers.ContentLength is long length && length != size)
                throw new InvalidDataException("下载大小与来源记录不符。");
            await using (var output = File.Create(temporary))
            {
                await using var input = await response.Content.ReadAsStreamAsync(token);
                byte[] bytes = new byte[128 * 1024];
                int read;
                long total = 0, nextProgress = 0;
                while ((read = await input.ReadAsync(bytes, token)) != 0)
                {
                    total += read;
                    if (total > size) throw new InvalidDataException("EXE 下载超出预期大小。");
                    await output.WriteAsync(bytes.AsMemory(0, read), token);
                    if (total >= nextProgress)
                    {
                        progress?.Report($"正在下载 EXE · {Workspace.Size(total)} / {Workspace.Size(size)}");
                        nextProgress = total + 1024 * 1024;
                    }
                }
                if (total != size) throw new InvalidDataException("EXE 下载未完成。");
            }
            if (!IsX64Exe(temporary) || !await verify(temporary, token))
                throw new InvalidDataException("EXE 未通过格式和完整性校验。");
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            return path;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static bool IsX64Exe(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            return pe.PEHeaders.CoffHeader.Machine == Machine.Amd64 && pe.PEHeaders.PEHeader?.Magic == PEMagic.PE32Plus;
        }
        catch (BadImageFormatException) { return false; }
    }
}
