using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Vultured.Editor;

internal sealed class BuildBranding
{
    private const string MacIcon = "AppIcon.icns";
    private readonly BuildSettings _settings;

    public BuildBranding(string name, BuildSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
        _settings = settings;
        if (!Regex.IsMatch(settings.Version, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?\z",
                RegexOptions.CultureInvariant) ||
            !Version.TryParse(settings.Version.Split('-')[0], out var version) ||
            version.Major > 65534 || version.Minor > 65534 || version.Build > 65534)
            throw new ArgumentException("Use a version such as 1.0.0 or 1.0.0-beta.1, with each number below 65535.");
        NumericVersion = version.ToString(3);

        FileName = Regex.Replace(Name, @"[<>:""/\\|?*\x00-\x1f]", "-").TrimEnd('.', ' ');
        if (FileName.Length == 0) FileName = "App";
        if (Regex.IsMatch(FileName.Split('.')[0], @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            FileName = "App-" + FileName;

        var slug = Regex.Replace(FileName.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        BundleId = string.IsNullOrWhiteSpace(settings.BundleId)
            ? "com.vultured." + (slug.Length == 0 ? "app" : slug) : settings.BundleId.Trim();
        if (!Regex.IsMatch(BundleId, @"\A[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Use a reverse-DNS bundle ID such as com.example.app.");
    }

    public string Name { get; }
    public string FileName { get; }
    public string BundleId { get; }
    public string NumericVersion { get; }
    private string Description => string.IsNullOrWhiteSpace(_settings.Description) ? Name : _settings.Description;

    public void WritePublishProperties(string path, string? icon)
    {
        var properties = new XElement("PropertyGroup",
            Property("Product", Name),
            Property("AssemblyTitle", Description),
            Property("Description", Description),
            Property("Version", _settings.Version),
            Property("FileVersion", NumericVersion + ".0"),
            Property("Copyright", _settings.Copyright),
            new XElement("IncludeSourceRevisionInInformationalVersion", false));
        if (string.IsNullOrWhiteSpace(_settings.Company))
            properties.Add(new XElement("GenerateAssemblyCompanyAttribute", false));
        else
            properties.Add(Property("Company", _settings.Company));
        if (icon is not null) properties.Add(Property("ApplicationIcon", icon));
        new XDocument(new XElement("Project", properties)).Save(path);

        // XML and MSBuild have separate escaping rules. Protect literal property syntax in user text.
        static XElement Property(string key, string? value) => new(key,
            Regex.Replace(value ?? "", @"[%$@();?*']", match => $"%{(int)match.Value[0]:X2}"));
    }

    public XDocument CreateInfoPlist(bool hasIcon)
    {
        var entries = new Dictionary<string, string>
        {
            ["CFBundleIdentifier"] = BundleId,
            ["CFBundleName"] = Name,
            ["CFBundleDisplayName"] = Name,
            ["CFBundleExecutable"] = FileName,
            ["CFBundlePackageType"] = "APPL",
            ["CFBundleInfoDictionaryVersion"] = "6.0",
            ["CFBundleShortVersionString"] = NumericVersion,
            ["CFBundleVersion"] = NumericVersion,
        };
        if (hasIcon) entries["CFBundleIconFile"] = MacIcon;
        if (!string.IsNullOrWhiteSpace(_settings.Copyright))
            entries["NSHumanReadableCopyright"] = _settings.Copyright;
        return new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"),
                new XElement("dict", entries.SelectMany(entry =>
                    new[] { new XElement("key", entry.Key), new XElement("string", entry.Value) }))));
    }

    public string Package(string rid, string staged, string target, string payload, BuildIcons? icons)
    {
        var windows = rid.StartsWith("win-", StringComparison.Ordinal);
        var executable = FileName + (windows ? ".exe" : "");
        var previous = PlayerPublish.Executable(rid);
        if (previous != executable)
            File.Move(Path.Combine(payload, previous), Path.Combine(payload, executable));

        if (rid.StartsWith("osx-", StringComparison.Ordinal))
        {
            var contents = Path.GetDirectoryName(payload)!;
            CreateInfoPlist(icons is not null).Save(Path.Combine(contents, "Info.plist"));
            var resources = Directory.CreateDirectory(Path.Combine(contents, "Resources"));
            if (icons is not null)
            {
                using var output = File.Create(Path.Combine(resources.FullName, MacIcon));
                icons.WriteIcns(output);
            }
        }
        else if (!windows)
        {
            const string iconDirectory = "share/icons/hicolor/256x256/apps";
            var icon = BundleId + ".png";
            if (icons is not null)
            {
                Directory.CreateDirectory(Path.Combine(staged, iconDirectory));
                File.WriteAllBytes(Path.Combine(staged, iconDirectory, icon), icons.Png(256));
            }
            // A desktop entry can be installed independently of the payload and needs absolute paths.
            var installed = OperatingSystem.IsLinux() ? target : "/opt/" + BundleId;
            using var desktop = new StreamWriter(File.Open(Path.Combine(staged, BundleId + ".desktop"), FileMode.CreateNew));
            desktop.Write(CreateDesktopFile(installed + "/" + executable,
                icons is null ? null : installed + "/" + iconDirectory + "/" + icon));
        }
        return Path.GetRelativePath(staged, Path.Combine(payload, executable));
    }

    public string CreateDesktopFile(string executable, string? icon)
    {
        var command = "\"" + Regex.Replace(executable.Replace("%", "%%"), "[\"\\\\\u0060$]",
            match => "\\" + match.Value) + "\"";
        return $"[Desktop Entry]\nType=Application\nName={Escape(Name)}\nComment={Escape(Description)}\n" +
               $"Exec={Escape(command)}\nTerminal=false\n" +
               (icon is null ? "" : $"Icon={Escape(icon)}\n");

        static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\n", "\\n")
            .Replace("\r", "\\r").Replace("\t", "\\t").Replace(" ", "\\s");
    }
}
