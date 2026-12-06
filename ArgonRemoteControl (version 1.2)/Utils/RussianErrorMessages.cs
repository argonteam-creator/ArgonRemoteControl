using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;

namespace ArgonRemoteControl.Utils;

/// <summary>Converts technical exceptions into Russian messages suitable for the user interface.</summary>
public static class RussianErrorMessages
{
    public static string From(Exception? exception)
    {
        if (exception is null)
            return "Произошла неизвестная ошибка.";

        while (exception is AggregateException aggregate && aggregate.InnerExceptions.Count == 1)
            exception = aggregate.InnerExceptions[0];

        // Preserve messages explicitly created by this application in Russian.
        if (ContainsCyrillic(exception.Message))
            return exception.Message;

        return exception switch
        {
            SocketException socket => FromSocketError(socket),
            AuthenticationException => "Не удалось установить защищённое соединение. Проверьте IP-адрес, порт и сертификат сервера.",
            CryptographicException => "Не удалось обработать сертификат или криптографические данные.",
            UnauthorizedAccessException => "Подключение не подтверждено. Сверьте восьмизначные коды и убедитесь, что оба пользователя подтвердили соединение.",
            JsonException => "Получены данные в неверном формате.",
            InvalidDataException => "Получены повреждённые или несовместимые данные от другого устройства.",
            OperationCanceledException => "Операция отменена или время ожидания истекло.",
            TimeoutException => "Время ожидания операции истекло. Проверьте подключение и повторите попытку.",
            FileNotFoundException => "Не найден необходимый файл.",
            DirectoryNotFoundException => "Не найдена необходимая папка.",
            PlatformNotSupportedException => "Эта операция не поддерживается текущей версией Windows или .NET.",
            OutOfMemoryException => "Недостаточно оперативной памяти для завершения операции.",
            IOException => "Не удалось выполнить операцию ввода-вывода или сетевой обмен. Возможно, соединение было прервано.",
            ArgumentException => "Переданы некорректные параметры. Проверьте введённые данные.",
            InvalidOperationException => "Операцию не удалось выполнить в текущем состоянии приложения.",
            _ => "Произошла непредвиденная ошибка. Проверьте настройки и подключение, затем повторите попытку."
        };
    }

    private static string FromSocketError(SocketException exception) => exception.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => "Подключение отклонено. Убедитесь, что сервер запущен и указан правильный порт.",
        SocketError.TimedOut => "Время ожидания подключения истекло. Проверьте адрес и доступность компьютера.",
        SocketError.HostNotFound or SocketError.NoData => "Не удалось найти компьютер по указанному адресу.",
        SocketError.NetworkUnreachable or SocketError.HostUnreachable => "Компьютер недоступен в сети. Проверьте IP-адрес и сетевое подключение.",
        SocketError.AddressAlreadyInUse => "Указанный сетевой порт уже используется другим приложением.",
        SocketError.AccessDenied => "Доступ к сетевому порту запрещён. Проверьте права и настройки брандмауэра Windows.",
        SocketError.ConnectionReset or SocketError.ConnectionAborted => "Удалённый компьютер разорвал соединение.",
        _ => "Произошла сетевая ошибка. Проверьте IP-адрес, порт, подключение и настройки брандмауэра Windows."
    };

    private static bool ContainsCyrillic(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Any(ch => ch is >= '\u0400' and <= '\u04FF');
}
