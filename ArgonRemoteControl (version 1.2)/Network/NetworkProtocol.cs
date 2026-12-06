using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArgonRemoteControl.Network;

public sealed record NetworkPacket(MessageHeader Header, byte[] Data);

public static class NetworkProtocol
{
    public const int CurrentProtocolVersion = 2;
    public const int MaxHeaderLength = 64 * 1024;
    public const int MaxPayloadLength = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            MaxDepth = 32
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
    public static T? Deserialize<T>(byte[] data) => JsonSerializer.Deserialize<T>(data, JsonOptions);

    public static async Task WritePacketAsync(Stream stream, MessageHeader header, byte[]? data, CancellationToken cancellationToken = default)
    {
        data ??= Array.Empty<byte>();
        if (!Enum.IsDefined(header.Type)) throw new InvalidDataException("Неизвестный тип сетевого сообщения.");
        var payloadLimit = GetPayloadLimit(header.Type);
        if (data.Length > payloadLimit)
            throw new InvalidDataException($"Размер данных сообщения {header.Type} превышает допустимый предел ({payloadLimit} байт).");

        header.ProtocolVersion = CurrentProtocolVersion;
        header.DataLength = data.Length;
        var json = Serialize(header);
        if (json.Length is <= 0 or > MaxHeaderLength)
            throw new InvalidDataException("Недопустимая длина заголовка сетевого пакета.");

        var lengthPrefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lengthPrefix, json.Length);
        await stream.WriteAsync(lengthPrefix, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        if (data.Length > 0)
            await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<NetworkPacket> ReadPacketAsync(Stream stream, CancellationToken cancellationToken = default, int maxPayloadLength = MaxPayloadLength)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
        var headerLength = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (headerLength is <= 0 or > MaxHeaderLength)
            throw new InvalidDataException($"Получен заголовок сетевого пакета недопустимой длины: {headerLength}.");

        var json = new byte[headerLength];
        await stream.ReadExactlyAsync(json, cancellationToken).ConfigureAwait(false);
        var header = Deserialize<MessageHeader>(json)
            ?? throw new InvalidDataException("Заголовок сетевого пакета пуст или повреждён.");

        if (header.ProtocolVersion != CurrentProtocolVersion)
            throw new InvalidDataException($"Версия сетевого протокола не поддерживается: {header.ProtocolVersion}.");
        if (!Enum.IsDefined(header.Type))
            throw new InvalidDataException("Получен неизвестный тип сетевого сообщения.");
        if (maxPayloadLength < 0 || maxPayloadLength > MaxPayloadLength)
            throw new InvalidDataException("Внутренняя настройка ограничения размера сетевого сообщения задана неверно.");
        var typeLimit = GetPayloadLimit(header.Type);
        var effectiveLimit = Math.Min(maxPayloadLength, typeLimit);
        if (header.DataLength < 0 || header.DataLength > effectiveLimit)
            throw new InvalidDataException($"Получена недопустимая длина данных для сообщения {header.Type}: {header.DataLength}.");

        var payload = new byte[header.DataLength];
        if (payload.Length > 0)
            await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);

        return new NetworkPacket(header, payload);
    }

    public static int GetPayloadLimit(MessageType type) => type switch
    {
        MessageType.PairingStart or MessageType.PairingDecision or MessageType.PairingResult or MessageType.StreamStatus => 4 * 1024,
        MessageType.Command or MessageType.Input => 16 * 1024,
        MessageType.Clipboard => 1 * 1024 * 1024,
        MessageType.Disconnect => 1024,
        MessageType.Frame or MessageType.Screenshot => MaxPayloadLength,
        _ => 0
    };
}
