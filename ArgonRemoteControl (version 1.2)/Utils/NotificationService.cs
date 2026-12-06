namespace ArgonRemoteControl.Utils;

public enum NotificationKind
{
    Information,
    Success,
    Error
}

public sealed record AppNotification(string Message, NotificationKind Kind);

/// <summary>Передаёт краткие сообщения из экранов в общую верхнюю панель уведомлений.</summary>
public sealed class NotificationService
{
    public event Action<AppNotification>? NotificationRequested;

    public void Show(string? message, NotificationKind? kind = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var normalized = Normalize(message.Trim());
        var level = kind ?? DetectKind(normalized);
        NotificationRequested?.Invoke(new AppNotification(normalized, level));
    }

    private static string Normalize(string message)
    {
        if (message.StartsWith("Сервер запущен по адресу ", StringComparison.Ordinal))
            return "Сервер запущен. Данные для подключения доступны в одноимённом разделе.";
        if (message.StartsWith("Настройки применены. Сервер принимает подключения", StringComparison.Ordinal))
            return "Настройки сохранены, сервер перезапущен.";
        if (message.StartsWith("Ожидание подтверждения запуска трансляции", StringComparison.Ordinal))
            return "Запрос на запуск трансляции отправлен.";
        if (message.StartsWith("Ожидание подтверждения остановки трансляции", StringComparison.Ordinal))
            return "Запрос на остановку трансляции отправлен.";
        return message;
    }

    private static NotificationKind DetectKind(string message)
    {
        var lower = message.ToLowerInvariant();
        if (lower.Contains("ошиб") || lower.Contains("не удалось") || lower.Contains("некоррект") ||
            lower.Contains("отклонен") || lower.Contains("отклонён") || lower.Contains("не получено подтверждение") ||
            lower.Contains("не найден") || lower.Contains("не поддерживается"))
            return NotificationKind.Error;

        if (lower.Contains("сервер остановлен")) return NotificationKind.Information;

        if (lower.Contains("запущен") || lower.Contains("установлено") || lower.Contains("подключено") ||
            lower.Contains("получен") || lower.Contains("удалено") ||
            lower.Contains("сохранен") || lower.Contains("сохранён"))
            return NotificationKind.Success;

        return NotificationKind.Information;
    }
}
