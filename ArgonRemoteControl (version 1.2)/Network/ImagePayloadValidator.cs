using System.Buffers.Binary;

namespace ArgonRemoteControl.Network;

/// <summary>Validates PNG/JPEG headers before a decoder allocates image buffers.</summary>
public static class ImagePayloadValidator
{
    public const int MaxDimension = 8192;
    public const long MaxPixels = 33_554_432; // 32 megapixels
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static void Validate(ReadOnlySpan<byte> data)
    {
        int width, height;
        if (data.Length >= 24 && data[..8].SequenceEqual(PngSignature))
        {
            if (!data.Slice(12, 4).SequenceEqual("IHDR"u8))
                throw new InvalidDataException("Заголовок PNG-изображения повреждён.");
            var w = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
            var h = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
            if (w > int.MaxValue || h > int.MaxValue) throw new InvalidDataException("Размер PNG-изображения слишком велик.");
            width = (int)w; height = (int)h;
        }
        else if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            (width, height) = ReadJpegDimensions(data);
        }
        else
        {
            throw new InvalidDataException("Получено изображение неподдерживаемого или повреждённого формата.");
        }

        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || (long)width * height > MaxPixels)
            throw new InvalidDataException($"Размер изображения {width}×{height} превышает безопасный предел.");
    }

    private static (int Width, int Height) ReadJpegDimensions(ReadOnlySpan<byte> data)
    {
        var position = 2;
        while (position < data.Length)
        {
            while (position < data.Length && data[position] != 0xFF) position++;
            if (position >= data.Length) break;
            while (position < data.Length && data[position] == 0xFF) position++;
            if (position >= data.Length) break;
            var marker = data[position++];
            if (marker is 0xD9 or 0xDA) break;
            if (marker is 0x01 or >= 0xD0 and <= 0xD8) continue;
            if (position + 2 > data.Length) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position, 2));
            if (length < 2 || position + length > data.Length) throw new InvalidDataException("Сегмент JPEG-изображения повреждён.");
            if (IsStartOfFrame(marker))
            {
                if (length < 7) throw new InvalidDataException("Заголовок JPEG-изображения повреждён.");
                var height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position + 3, 2));
                var width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position + 5, 2));
                return (width, height);
            }
            position += length;
        }
        throw new InvalidDataException("В JPEG-изображении не найден корректный заголовок с размерами.");
    }

    private static bool IsStartOfFrame(byte marker) => marker is
        0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or
        0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;
}
