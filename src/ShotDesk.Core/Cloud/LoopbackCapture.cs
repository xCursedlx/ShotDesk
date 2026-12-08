using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ShotDesk.Core;

/// <summary>Принимает возврат из браузера на локальном адресе 127.0.0.1:порт (без прав администратора и без HttpListener).</summary>
public sealed class LoopbackCapture : IDisposable
{
    readonly TcpListener _l;
    public int Port { get; }
    LoopbackCapture(TcpListener l) { _l = l; Port = ((IPEndPoint)l.LocalEndpoint).Port; }

    /// <summary>Занимает порт; null, если порт занят (тогда вход идёт с ручным вводом кода).</summary>
    public static LoopbackCapture? TryStart(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            l.Start(1);
            return new LoopbackCapture(l);
        }
        catch (SocketException) { return null; }
    }

    public sealed record Result(string? Code, string? State, string? Error);

    const string Page = "<!doctype html><html lang=\"ru\"><meta charset=\"utf-8\"><title>ShotDesk</title>" +
        "<body style=\"font-family:Segoe UI,sans-serif;background:#1b1d22;color:#eee;text-align:center;padding-top:15vh\">" +
        "<h2>{0}</h2><p>Эту вкладку можно закрыть и вернуться в ShotDesk.</p></body></html>";

    /// <summary>Ждёт запрос на path с кодом. Посторонние запросы (иконка, чужие пути) получают 404 и не мешают.</summary>
    public async Task<Result> WaitAsync(string path, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                using var client = await _l.AcceptTcpClientAsync(cts.Token).ConfigureAwait(false);
                var res = await HandleAsync(client, path, cts.Token).ConfigureAwait(false);
                if (res != null) return res;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new CloudException(CloudErrorKind.NotSignedIn, "время ожидания входа истекло"); }
        catch (ObjectDisposedException) { throw new OperationCanceledException(ct); }
        catch (SocketException) { throw new OperationCanceledException(ct); }   // слушатель остановлен: новый вход или выход
    }

    static async Task<Result?> HandleAsync(TcpClient c, string path, CancellationToken ct)
    {
        try
        {
            var stream = c.GetStream();
            var buf = new byte[8192]; int n = 0;
            using var rt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            rt.CancelAfter(TimeSpan.FromSeconds(5));
            while (n < buf.Length)
            {
                int r = await stream.ReadAsync(buf.AsMemory(n), rt.Token).ConfigureAwait(false);
                if (r == 0) break;
                n += r;
                if (Encoding.ASCII.GetString(buf, 0, n).Contains("\r\n")) break;   // достаточно строки запроса
            }
            var first = Encoding.ASCII.GetString(buf, 0, n).Split('\n')[0].Trim();
            var parts = first.Split(' ');
            if (parts.Length < 2 || parts[0] != "GET") { await RespondAsync(stream, 404, "Не то", ct); return null; }
            var target = parts[1];
            var q = target.IndexOf('?');
            var p = q < 0 ? target : target.Substring(0, q);
            if (p != path) { await RespondAsync(stream, 404, "Не найдено", ct); return null; }
            string? code = null, state = null, error = null;
            if (q >= 0)
                foreach (var kv in target.Substring(q + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var i = kv.IndexOf('=');
                    var k = i < 0 ? kv : kv.Substring(0, i);
                    var v = i < 0 ? "" : Uri.UnescapeDataString(kv.Substring(i + 1).Replace('+', ' '));
                    if (k == "code") code = v; else if (k == "state") state = v; else if (k == "error") error = v;
                }
            if (code == null && error == null) { await RespondAsync(stream, 400, "Нет кода", ct); return null; }
            await RespondAsync(stream, 200, error != null ? "Доступ не разрешён" : "Готово: вход выполнен", ct);
            return new Result(code, state, error);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }   // молчащее соединение
    }

    static async Task RespondAsync(NetworkStream s, int code, string title, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(string.Format(Page, System.Net.WebUtility.HtmlEncode(title)));
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(head, ct).ConfigureAwait(false);
        await s.WriteAsync(body, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() { try { _l.Stop(); } catch (SocketException) { } }
}
