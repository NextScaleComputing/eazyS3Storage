using System.Text;

namespace EazyStorage.Service.Areas.S3API;

/// <summary>
/// Decodes request bodies encoded with the AWS "aws-chunked" transfer encoding used by the AWS SDKs when
/// signing uploads with STREAMING-AWS4-HMAC-SHA256-PAYLOAD (with or without a trailing checksum trailer).
/// Each chunk is framed as "{hex-size}[;chunk-signature=...]\r\n{data}\r\n", terminated by a zero-size chunk.
/// </summary>
internal static class AwsChunkedDecoder
{
    public static async Task<Stream> DecodeAsync(Stream input, CancellationToken cancellationToken)
    {
        var reader = new ChunkedLineReader(input);
        var output = new MemoryStream();

        while (true)
        {
            var sizeLine = await reader.ReadLineAsync(cancellationToken);
            if (sizeLine is null) break;
            if (sizeLine.Length == 0) continue;

            var semicolonIndex = sizeLine.IndexOf(';');
            var sizeText = semicolonIndex >= 0 ? sizeLine[..semicolonIndex] : sizeLine;
            var chunkSize = Convert.ToInt32(sizeText, 16);

            if (chunkSize == 0)
            {
                string? trailerLine;
                while (!string.IsNullOrEmpty(trailerLine = await reader.ReadLineAsync(cancellationToken))) { }
                break;
            }

            var buffer = new byte[chunkSize];
            await reader.ReadExactAsync(buffer, cancellationToken);
            output.Write(buffer, 0, buffer.Length);
            await reader.ReadLineAsync(cancellationToken); // trailing CRLF after chunk data
        }

        output.Position = 0;
        return output;
    }

    private sealed class ChunkedLineReader(Stream stream)
    {
        private readonly byte[] buffer = new byte[8192];
        private int bufferLength;
        private int bufferPosition;

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            List<byte>? bytes = null;
            while (true)
            {
                var value = await ReadByteAsync(cancellationToken);
                if (value < 0)
                    return bytes is null ? null : Encoding.ASCII.GetString(bytes.ToArray());

                if (value == '\n')
                {
                    if (bytes is { Count: > 0 } && bytes[^1] == '\r')
                        bytes.RemoveAt(bytes.Count - 1);
                    return bytes is null ? string.Empty : Encoding.ASCII.GetString(bytes.ToArray());
                }

                bytes ??= [];
                bytes.Add((byte)value);
            }
        }

        public async Task ReadExactAsync(byte[] destination, CancellationToken cancellationToken)
        {
            var offset = 0;
            while (offset < destination.Length)
            {
                if (bufferPosition >= bufferLength)
                {
                    bufferLength = await stream.ReadAsync(buffer, cancellationToken);
                    bufferPosition = 0;
                    if (bufferLength == 0) throw new EndOfStreamException("Unexpected end of aws-chunked request body.");
                }

                var toCopy = Math.Min(destination.Length - offset, bufferLength - bufferPosition);
                Array.Copy(buffer, bufferPosition, destination, offset, toCopy);
                bufferPosition += toCopy;
                offset += toCopy;
            }
        }

        private async Task<int> ReadByteAsync(CancellationToken cancellationToken)
        {
            if (bufferPosition >= bufferLength)
            {
                bufferLength = await stream.ReadAsync(buffer, cancellationToken);
                bufferPosition = 0;
                if (bufferLength == 0) return -1;
            }

            return buffer[bufferPosition++];
        }
    }
}
