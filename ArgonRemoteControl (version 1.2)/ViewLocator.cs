using Avalonia.Controls;
using Avalonia.Controls.Templates;
using AvaloniaControl = Avalonia.Controls.Control;
using ArgonRemoteControl.ViewModels;

namespace ArgonRemoteControl;

public sealed class ViewLocator : IDataTemplate
{
    public AvaloniaControl Build(object? data)
    {
        if (data is null)
            return new TextBlock { Text = "Не удалось открыть представление: отсутствуют данные." };

        var type = data.GetType();
        if (!type.Name.EndsWith("ViewModel", StringComparison.Ordinal))
            return new TextBlock { Text = "Не удалось открыть представление для текущего режима." };

        var viewName = type.FullName!
            .Replace("ViewModels", "Views", StringComparison.Ordinal)
            .Replace("ViewModel", "View", StringComparison.Ordinal);
        var viewType = type.Assembly.GetType(viewName);
        if (viewType is null)
            return new TextBlock { Text = "Представление для текущего режима не найдено. Проверьте файлы приложения." };

        return Activator.CreateInstance(viewType) as AvaloniaControl
            ?? new TextBlock { Text = "Не удалось создать окно для текущего режима." };
    }

    public bool Match(object? data) => data is ViewModelBase;
}
