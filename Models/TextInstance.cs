using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LargeScreenClockRevived.Models;

public sealed class TextInstance : INotifyPropertyChanged
{
    private string _id = Guid.NewGuid().ToString("N")[..8];

    public string Id
    {
        get => _id;
        set => Set(ref _id, SanitizeId(value));
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ComponentId => ComponentIds.TextPrefix + Id;

    public TextInstance Clone() => new() { Id = Id };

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
