using System.IO.Pipes;

namespace KAROS.Host.Diagnostics;

/// <summary>
/// Ensures only one KAROS instance runs per user session and forwards activation requests.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\KAROS_SingleInstance_Mutex";
    private const string PipeName = "KAROS_SingleInstance_IPC";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;

    public bool IsPrimaryInstance { get; }

    public SingleInstanceGuard()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        IsPrimaryInstance = createdNew;
    }

    public void StartListening(Action<string> onCommandReceived)
    {
        if (!IsPrimaryInstance) return;

        _listenTask = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(_cts.Token);
                    using var reader = new StreamReader(server);
                    var msg = await reader.ReadToEndAsync(_cts.Token);
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        onCommandReceived(msg.Trim());
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(150, _cts.Token).ConfigureAwait(false);
                }
            }
        }, _cts.Token);
    }

    public static bool SignalExistingInstance(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(600);
            using var writer = new StreamWriter(client);
            writer.Write(command);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listenTask?.Wait(300); } catch { }
        _cts.Dispose();
        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
