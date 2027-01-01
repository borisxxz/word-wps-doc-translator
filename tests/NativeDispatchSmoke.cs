using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DocTranslatorAddIn;
using Payload = System.Collections.Generic.Dictionary<string, object>;

// Check the actual DLL's HTTP boundary separately from the pane's in-memory
// transport. This executable has its own process-local, empty proxy settings.
internal static class NativeDispatchSmoke
{
    private delegate Task<Payload> Send(Payload req, CancellationToken token, int timeout, Func<Action, Task> dispatch);

    private static void Respond(TcpListener listener, string status, string body)
    {
        var accepted = listener.AcceptTcpClientAsync();
        if (!accepted.Wait(5000)) throw new TimeoutException("No request after dispatch");
        using (var client = accepted.Result)
        using (var stream = client.GetStream())
        using (var reader = new StreamReader(stream, Encoding.ASCII))
        {
            stream.ReadTimeout = 5000;
            if (reader.ReadLine() != "GET /synthetic HTTP/1.1") throw new Exception("Unexpected local request");
            while (!string.IsNullOrEmpty(reader.ReadLine())) { }
            string reply = "HTTP/1.1 " + status + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n" + body;
            var bytes = Encoding.ASCII.GetBytes(reply);
            stream.Write(bytes, 0, bytes.Length);
        }
    }

    public static void Run()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        var previous = WebRequest.DefaultWebProxy;
        try
        {
            WebRequest.DefaultWebProxy = new WebProxy();
            listener.Start();
            var method = typeof(NativeHttpProxy).GetMethod("SendAsync", BindingFlags.Static | BindingFlags.NonPublic);
            var send = (Send)Delegate.CreateDelegate(typeof(Send), method);
            var spec = new Payload { { "method", "GET" }, { "url", "http://" + listener.LocalEndpoint + "/synthetic" } };

            var refusal = new InvalidOperationException("Document no longer active");
            try
            {
                send(spec, CancellationToken.None, 5000, start => { throw refusal; }).GetAwaiter().GetResult();
                throw new Exception("HTTP dispatch ignored the refusal");
            }
            catch (InvalidOperationException ex) { if (ex != refusal) throw; }

            Action release = null;
            var gate = new TaskCompletionSource<bool>();
            var response = send(spec, CancellationToken.None, 5000, start => { release = start; return gate.Task; });
            if (release == null || response.IsCompleted || listener.Pending())
                throw new Exception("Request started before the document check");
            release();
            gate.SetResult(true);

            Respond(listener, "429 Too Many Requests\r\nRetry-After: 2", "Wait");
            var data = response.GetAwaiter().GetResult();
            if ((int)data["status"] != 429 || (int)data["retryAfterMs"] != 2000 || (string)data["body"] != "Wait" || listener.Pending())
                throw new Exception("Expected one dispatch and a complete rate-limit response");
            Console.WriteLine("[PASS] Native HTTP dispatch refusal, release and Retry-After on loopback");

            response = NativeHttpProxy.SendAsync(spec, CancellationToken.None, 5000);
            Respond(listener, "200 OK", "Ready");
            data = response.GetAwaiter().GetResult();
            if ((int)data["status"] != 200 || (int)data["retryAfterMs"] != 0 || (string)data["body"] != "Ready" || listener.Pending())
                throw new Exception("Standalone request without a batch failed");
            Console.WriteLine("[PASS] Standalone native HTTP request without a batch on loopback");
        }
        finally
        {
            listener.Stop();
            WebRequest.DefaultWebProxy = previous;
        }
    }
}
