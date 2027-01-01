using System.Diagnostics;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Models.Components;

namespace LargeScreenClockRevived.Services;

public sealed class CiComponentsService
{
    private readonly IServiceProvider _serviceProvider;

    public CiComponentsService(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public bool TryReadTextContent(out string? content)
    {
        content = null;
        try
        {
            var componentsService = _serviceProvider.GetService(typeof(IComponentsService)) as IComponentsService;
            var profile = componentsService?.CurrentComponents;
            if (profile is null) return false;

            var texts = new List<string>();
            foreach (var line in profile.Lines)
                foreach (var child in line.Children)
                    Collect(child, texts);

            content = texts.Count > 0 ? string.Join("\n", texts) : null;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CiComponentsService] 读取 ClassIsland 文本组件失败：{ex.Message}");
            return false;
        }
    }

    private static void Collect(ComponentSettings component, List<string> texts)
    {
        if (component.Settings is not null)
        {
            var text = CiComponentsReader.Extract(component.Settings);
            if (!string.IsNullOrEmpty(text)) texts.Add(text);
        }

        if (component.Children is not null)
            foreach (var child in component.Children)
                Collect(child, texts);
    }
}
