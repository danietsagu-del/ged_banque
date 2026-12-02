using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ged_banque.Tests.Infrastructure;

/// <summary>A minimal SMTP relay that accepts every message and records who it was for and what it said.</summary>
public sealed class FakeSmtpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public FakeSmtpServer()
    {
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public List<(string Recipient, string Data)> Messages { get; } = [];

    /// <summary>Answers every recipient with a permanent 550 that repeats the address, as real relays do.</summary>
    public bool RejectRecipients { get; set; }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
            var recipients = new List<string>();

            await writer.WriteLineAsync("220 fake ready");
            while (await reader.ReadLineAsync() is { } line)
            {
                var command = line.ToUpperInvariant();
                if (command.StartsWith("EHLO") || command.StartsWith("HELO")) await writer.WriteLineAsync("250 ok");
                else if (command.StartsWith("MAIL FROM")) { recipients.Clear(); await writer.WriteLineAsync("250 ok"); }
                else if (command.StartsWith("RCPT TO"))
                {
                    var address = line[(line.IndexOf('<') + 1)..line.IndexOf('>')];
                    if (RejectRecipients) { await writer.WriteLineAsync($"550 Mailbox {address} unavailable"); continue; }
                    recipients.Add(address);
                    await writer.WriteLineAsync("250 ok");
                }
                else if (command == "DATA")
                {
                    await writer.WriteLineAsync("354 go");
                    var data = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } dataLine && dataLine != ".") data.AppendLine(dataLine);
                    lock (Messages) foreach (var recipient in recipients) Messages.Add((recipient, data.ToString()));
                    await writer.WriteLineAsync("250 queued");
                }
                else if (command == "QUIT") { await writer.WriteLineAsync("221 bye"); break; }
                else await writer.WriteLineAsync("250 ok");
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _stop.Dispose();
    }
}
