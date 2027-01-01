using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LargeScreenClockRevived.Models;

public sealed class ImageInstance : INotifyPropertyChanged
{
    private string _id = Guid.NewGuid().ToString("N")[..8];
    private string _name = "";
    private string _file = "";
    private int _stretch;

    public string Id
    {
        get => _id;
        set => Set(ref _id, SanitizeId(value));
    }

    /// <summary>自定义名称；留空时使用默认的「贴纸 N」显示名。</summary>
    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? "");
    }

    public string File
    {
        get => _file;
        set => Set(ref _file, value ?? "");
    }

    public int Stretch
    {
        get => _stretch;
        set => Set(ref _stretch, Math.Clamp(value, 0, 2));
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ComponentId => ComponentIds.ImagePrefix + Id;

    public ImageInstance Clone() => new() { Id = Id, Name = Name, File = File, Stretch = Stretch };

    private static string SanitizeId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Guid.NewGuid().ToString("N")[..8];
        var chars = value.Trim().ToLowerInvariant()
            .Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            .ToArray();
        return chars.Length == 0 ? Guid.NewGuid().ToString("N")[..8] : new string(chars);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public static class ComponentIds
{

    public const string ImagePrefix = "image:";
    public const string TextPrefix = "text:";

    /// <summary>毛玻璃文字材质仅允许用于四个时钟数字组件。</summary>
    public static bool IsClockComponent(string? componentId)
        => componentId is "clockHour" or "clockMinute" or "clockSecond" or "clockMs";

    public static bool TryGetImageInstanceId(string? componentId, out string instanceId)
    {
        instanceId = "";
        if (componentId is null) return false;
        if (!componentId.StartsWith(ImagePrefix, StringComparison.Ordinal)) return false;
        instanceId = componentId[ImagePrefix.Length..];
        return instanceId.Length > 0;
    }

    public static bool TryGetTextInstanceId(string? componentId, out string instanceId)
    {
        instanceId = "";
        if (componentId is null) return false;
        if (!componentId.StartsWith(TextPrefix, StringComparison.Ordinal)) return false;
        instanceId = componentId[TextPrefix.Length..];
        return instanceId.Length > 0;
    }
}
