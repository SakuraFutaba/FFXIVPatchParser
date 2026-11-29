using System.Text.RegularExpressions;

namespace FFXIVPatchParser;

public static class GameDirectoryLayout
{
    private const string UserRoot = @"my games/final fantasy xiv - a realm reborn";
    private const string Character = @"ffxiv_chr[0-9a-f]{16}";
    private const string Repo = @"(?:ffxiv|ex[1-9][0-9]?)";

    private static readonly Regex DirectoryPath = Pattern(
        @"(?:sqpack|movie)(?:/" + Repo + @")?|launcher3configs|my games|" + UserRoot +
        @"(?:/(?:screenshots|replay|cfgcopy|" + Character + @"(?:/log)?))?");

    private static readonly Regex ClientFile = Pattern(
        @"ffxiv(?:_dx11)?\.exe|ffxivgame\.(?:bck|ver)|bink2w(?:32|64)\.dll|nvngx_dlss\.dll|" +
        @"xinputxiv[39]\.dll|license\.txt|fileinfo\.fiin|localversion3\.xml|" +
        @"launcher3configs/(?:launcherconfig\.xml|log\.property|newversioncenter\.ini|sdologinconfig\.json)|" +
        @"sqpack/(?<exp>ex[1-9][0-9]?)/\k<exp>\.(?:ver|bck)|" +
        @"movie/" + Repo + @"/(?:[0-9]{5}\.(?:dat|bk2)|fileinfo\.fiin)");

    private static readonly Regex Archive = Pattern(
        @"sqpack/(?<repo>" + Repo + @")/(?:0[0-9a-c]|12|13)(?<exp>[0-9a-f]{2})[0-9a-f]{2}\.win32\.(?:index2?|dat[0-7])");

    private static readonly Regex UserFile = Pattern(UserRoot + @"/(?:" +
        @"(?:ffxiv(?:_boot)?\.cfg|macrosys\.dat|ffxiv_chara_[0-9]{2}\.dat)(?:\.old)?|" +
        @"screenshots/ffxiv_[0-9]{8}_[0-9]{6}_[0-9]{3}\.(?:png|jpe?g|bmp)|" +
        @"replay/ffxiv_[0-9a-f]{16}_[0-9]{3}\.dat(?:\.old)?|cfgcopy/ffxiv_cfgcpy[0-9a-f]{16}\.dat(?:\.old)?|" +
        Character + @"/(?:log/[0-9a-f]{8}\.log|(?:acq|addon|common|control[01]|gearset|gs|hotbar|itemfdr|" +
        @"itemodr|keybind|logfltr|macro|uisave)\.dat(?:\.old)?))");

    public static bool IsVisible(string gameDirectory, FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            return false;
        string path = Path.GetRelativePath(gameDirectory, entry.FullName).Replace('\\', '/');
        if (entry is DirectoryInfo)
            return DirectoryPath.IsMatch(path);
        if (ClientFile.IsMatch(path) || UserFile.IsMatch(path))
            return true;
        var archive = Archive.Match(path);
        if (!archive.Success)
            return false;
        string repo = archive.Groups["repo"].Value;
        int expansion = repo.Equals("ffxiv", StringComparison.OrdinalIgnoreCase) ? 0 : int.Parse(repo.AsSpan(2));
        return Convert.ToInt32(archive.Groups["exp"].Value, 16) == expansion;
    }

    private static Regex Pattern(string pattern) => new(
        @"\A(?:" + pattern + @")\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
