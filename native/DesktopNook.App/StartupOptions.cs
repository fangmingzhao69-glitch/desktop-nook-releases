using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopNook.App;
internal sealed class StartupOptions(string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run",string settingsKey = @"Software\DesktopNook\Settings",string? preferencesPath=null,bool fileOnly=false)
{
    private sealed class Preferences {public bool? CloseEndsProcess {get;set;} public WindowSizePreference? WindowSize {get;set;} [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]public string? CollectView {get;set;} [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]public string? MotionMode {get;set;} [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]public string? PanelStyle {get;set;} [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]public string? Theme {get;set;} [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]public string? ColorTheme {get;set;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? UpdateChannel {get;set;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? VisualStyle {get;set;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public bool? PanelPinned {get;set;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int StandbyMinutes {get;set;}
    }
    private static Preferences? TryReadPreferences(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) : null; }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private Preferences? ReadPreferences() => preferencesPath is null ? null :
        TryReadPreferences(preferencesPath) ?? TryReadPreferences(preferencesPath + ".bak");

    private void SavePreferences(Preferences value)
    {
        if (preferencesPath is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(preferencesPath)!);
        string temp = preferencesPath + ".tmp-" + Guid.NewGuid().ToString("N");
        string backup = temp + ".bak";
        try
        {
            bool hasPrimary = File.Exists(preferencesPath);
            bool primaryValid = hasPrimary && TryReadPreferences(preferencesPath) is not null;
            if (hasPrimary) File.Copy(preferencesPath, temp);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(true);
            }
            if (primaryValid)
            {
                File.Copy(preferencesPath, backup);
                if (TryReadPreferences(backup) is not null) File.Move(backup, preferencesPath + ".bak", true);
            }
            else if (hasPrimary) File.Copy(preferencesPath, preferencesPath + ".damaged-" + Guid.NewGuid().ToString("N"));
            File.Move(temp, preferencesPath, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (File.Exists(backup)) File.Delete(backup);
        }
    }
    private string? SavedCollectView {get{var saved=ReadPreferences()?.CollectView;if(saved is "icons" or "details")return saved;if(fileOnly&&ReadPreferences() is not null)return null;using var key=Registry.CurrentUser.OpenSubKey(settingsKey);return key?.GetValue("CollectView") as string;}}
    private string? SavedMotionMode {get{var saved=ReadPreferences()?.MotionMode;if(saved is "system" or "on" or "off")return saved;if(fileOnly&&ReadPreferences() is not null)return null;using var key=Registry.CurrentUser.OpenSubKey(settingsKey);return key?.GetValue("MotionMode") as string;}}
    private Preferences Snapshot()
    {
        var current = ReadPreferences();
        return new() { CloseEndsProcess=CloseEndsProcess, WindowSize=ReadWindowSize(),
            CollectView=SavedCollectView, MotionMode=SavedMotionMode, PanelStyle=current?.PanelStyle,
            Theme=current?.Theme, ColorTheme=current?.ColorTheme, UpdateChannel=current?.UpdateChannel, VisualStyle=current?.VisualStyle,
            PanelPinned=current?.PanelPinned, StandbyMinutes=current?.StandbyMinutes ?? 0 };
    }

    internal static readonly (int Value, string Label)[] StandbyChoices =
        [(0, "不休眠"), (5, "5 分钟后"), (15, "15 分钟后"), (30, "30 分钟后")];

    internal int StandbyMinutes
    {
        get
        {
            int value = ReadPreferences()?.StandbyMinutes ?? 0;
            return StandbyChoices.Any(choice => choice.Value == value) ? value : 0;
        }
        set
        {
            if (!StandbyChoices.Any(choice => choice.Value == value))
                throw new ArgumentOutOfRangeException(nameof(value));
            var preferences = Snapshot();
            preferences.StandbyMinutes = value;
            SavePreferences(preferences);
        }
    }

    internal bool PanelPinned
    {
        get => ReadPreferences()?.PanelPinned == true;
        set { var preferences = Snapshot(); preferences.PanelPinned = value ? true : null; SavePreferences(preferences); }
    }

    internal string VisualStyle
    {
        get => ReadPreferences()?.VisualStyle is "mist" or "glass" or "crystal" ? ReadPreferences()!.VisualStyle! : "paper";
        set
        {
            if (value is not ("paper" or "mist" or "glass" or "crystal")) throw new ArgumentException("无效界面风格。", nameof(value));
            var preferences = Snapshot(); preferences.VisualStyle = value == "paper" ? null : value;
            SavePreferences(preferences);
        }
    }

    internal UpdateSource UpdateChannel
    {
        get => ReadPreferences()?.UpdateChannel switch
        {
            "github" => UpdateSource.GitHubOnly,
            "gitee" => UpdateSource.GiteeOnly,
            _ => UpdateSource.Auto
        };
        set
        {
            var preferences = Snapshot();
            preferences.UpdateChannel = value switch
            {
                UpdateSource.Auto => null,
                UpdateSource.GitHubOnly => "github",
                UpdateSource.GiteeOnly => "gitee",
                _ => throw new ArgumentException("无效更新来源。", nameof(value))
            };
            SavePreferences(preferences);
        }
    }

    internal string ColorTheme
    {
        get => FoldTheme.Find(ReadPreferences()?.ColorTheme).Id;
        set
        {
            var theme = FoldTheme.Find(value);
            if (theme.Id != value) throw new ArgumentException("无效配色。", nameof(value));
            var preferences = Snapshot();
            preferences.ColorTheme = theme.Id == FoldTheme.All[0].Id ? null : theme.Id;
            SavePreferences(preferences);
        }
    }
    internal string ThemeMode
    {
        get
        {
            var theme = ReadPreferences()?.Theme;
            return theme is "dark" or "system" ? theme : "light";
        }
        set
        {
            if (value is not ("light" or "dark" or "system")) throw new ArgumentException("无效面板主题。", nameof(value));
            var preferences = Snapshot();
            preferences.Theme = value == "light" ? null : value;
            SavePreferences(preferences);
        }
    }
    internal string MotionMode
    {
        get=>SavedMotionMode is "on" or "off"?SavedMotionMode:"system";
        set{if(value is not ("system" or "on" or "off"))throw new ArgumentException("无效动画设置。");var preferences=Snapshot();preferences.MotionMode=value;SavePreferences(preferences);if(fileOnly)return;using var key=Registry.CurrentUser.CreateSubKey(settingsKey,true);key.SetValue("MotionMode",value);key.Flush();}
    }
    internal PanelEffect PanelStyle
    {
        get => Enum.TryParse<PanelEffect>(ReadPreferences()?.PanelStyle, out var style) && Enum.IsDefined(style)
            ? style : PanelEffect.Shutters;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentException("无效开合样式。", nameof(value));
            var preferences = Snapshot();
            preferences.PanelStyle = value == PanelEffect.Shutters ? null : value.ToString();
            SavePreferences(preferences);
        }
    }
    internal string DefaultCollectView
    {
        get=>SavedCollectView=="details"?"details":"icons";
        set{if(value is not ("icons" or "details"))throw new ArgumentException("无效的添加视图。");var preferences=Snapshot();preferences.CollectView=value;SavePreferences(preferences);if(fileOnly)return;using var key=Registry.CurrentUser.CreateSubKey(settingsKey,true);key.SetValue("CollectView",value);key.Flush();}
    }
    internal void PersistForUpdate()=>SavePreferences(Snapshot());
    private const string ValueName="DesktopNook";
    internal WindowSizePreference ReadWindowSize()
    {
        if(ReadPreferences()?.WindowSize is WindowSizePreference saved)return saved.Validated();if(fileOnly&&ReadPreferences() is not null)return new();
        try{using var key=Registry.CurrentUser.OpenSubKey(settingsKey);return (System.Text.Json.JsonSerializer.Deserialize<WindowSizePreference>(key?.GetValue("WindowSize") as string??"{}")??new()).Validated();}catch{return new();}
    }
    internal void WriteWindowSize(WindowSizePreference value){var preferences=Snapshot();preferences.WindowSize=value.Validated();SavePreferences(preferences);if(fileOnly)return;using var key=Registry.CurrentUser.CreateSubKey(settingsKey,true);key.SetValue("WindowSize",System.Text.Json.JsonSerializer.Serialize(value.Validated()),RegistryValueKind.String);key.Flush();}
    public bool Enabled {get{using var key=Registry.CurrentUser.OpenSubKey(runKey);return key?.GetValue(ValueName) is string value&&!string.IsNullOrWhiteSpace(value);}}
    public string? Command {get{using var key=Registry.CurrentUser.OpenSubKey(runKey);return key?.GetValue(ValueName) as string;}}
    public bool CloseEndsProcess {get{if(ReadPreferences()?.CloseEndsProcess is bool saved)return saved;if(fileOnly&&ReadPreferences() is not null)return true;using var key=Registry.CurrentUser.OpenSubKey(settingsKey);return key?.GetValue("CloseEndsProcess") is not int value || value!=0;}set{var preferences=Snapshot();preferences.CloseEndsProcess=value;SavePreferences(preferences);if(fileOnly)return;using var key=Registry.CurrentUser.CreateSubKey(settingsKey,true);key.SetValue("CloseEndsProcess",value?1:0,RegistryValueKind.DWord);key.Flush();}}
    public void SetEnabled(bool enabled,string? executable=null)
    {
        using var key=Registry.CurrentUser.CreateSubKey(runKey,true);
        if(enabled)
        {
            executable??=Environment.ProcessPath??throw new InvalidOperationException("无法确定程序位置。");
            if(executable.Contains('"'))throw new ArgumentException("程序路径无效。");
            var command="\""+executable+"\" --autostart";
            if(command.Length>260)throw new InvalidOperationException("程序路径过长，请将程序放在较短路径后启用自启。");
            key.SetValue(ValueName,command,RegistryValueKind.String);
        }
        else key.DeleteValue(ValueName,false);
        key.Flush();
    }
    public void RefreshEnabledPath(){if(Enabled)SetEnabled(true);}
}
