using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Net.Sockets;

namespace Onec.DebugAdapter.Services
{
    public class TcpDebugAdapterService : BackgroundService
    {
        private readonly ILogger<TcpDebugAdapterService> _logger;
        private readonly IServiceProvider _services;
        private readonly IHostApplicationLifetime _hostApplicationLifetime;
        private readonly int _port;
        private readonly bool _persistent;

        public TcpDebugAdapterService(IServiceProvider services, IHostApplicationLifetime hostApplicationLifetime, IConfiguration configuration, ILogger<TcpDebugAdapterService> logger)
        {
            _hostApplicationLifetime = hostApplicationLifetime;
            _services = services;
            _logger = logger;

            _port = configuration.GetValue("port", 4711);
            // --persistent=true: после завершения сессии продолжать принимать подключения.
            _persistent = configuration.GetValue("persistent", false);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                _logger.LogInformation("Сервер отладки DAP слушает порт {Port}, повторные подключения: {Persistent}", _port, _persistent);
                using var listener = TcpListener.Create(_port);
                listener.Start();

                await AcceptSessions(listener, stoppingToken);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
            }

            _logger.LogInformation("Сервер отладки DAP остановлен");
            _hostApplicationLifetime.StopApplication();
        }

        internal async Task AcceptSessions(TcpListener listener, CancellationToken stoppingToken)
        {
            do
            {
                using var client = await listener.AcceptTcpClientAsync(stoppingToken);
                _logger.LogInformation("Подключён клиент DAP {Endpoint}", client.Client.RemoteEndPoint);
                using var stream = client.GetStream();
                using var scope = _services.CreateScope();
                var adapter = scope.ServiceProvider.GetRequiredService<V8DebugAdapter>();

                try
                {
                    await adapter.Run(stream, stream, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // Ошибка или таймаут одного сеанса не завершают сервер.
                    _logger.LogError(ex.Message);
                }
                _logger.LogInformation("Сеанс DAP завершён");
            } while (_persistent && !stoppingToken.IsCancellationRequested);
        }
    }
}
