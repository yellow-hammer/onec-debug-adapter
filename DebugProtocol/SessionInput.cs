namespace Onec.DebugAdapter.DebugProtocol
{
    /// <summary>
    /// Диспетчер DAP вызывает ReadAsync сразу после возврата обработчика запроса.
    /// После disconnect ждём последний ответ и возвращаем EOF. Тогда диспетчер сам
    /// отправляет очередь сообщений и останавливается, не начиная новое чтение stdin.
    /// Входной поток принадлежит вызывающему коду и в TCP служит также для записи.
    /// </summary>
    internal sealed class SessionInput(Stream input) : Stream
    {
        public Task? DisconnectResponse { get; set; }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => DisconnectResponse is { } response
                ? EndAfter(response)
                : input.ReadAsync(buffer, offset, count, cancellationToken);

        private static async Task<int> EndAfter(Task response)
        {
            await response;
            return 0;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
