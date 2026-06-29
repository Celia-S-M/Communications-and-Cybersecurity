using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

/*
 * HttpMjpegSnapshotServer
 * -----------------------
 * Third version of the JPEG snapshot server, now using HTTP.
 *
 * Supported endpoints:
 * - GET /snapshot?w=360&h=240&q=70&fps=10
 *      returns one JPEG image
 *
 * - GET /mjpg?w=360&h=240&q=70&fps=10
 *      returns a multipart MJPG stream
 *
 * - GET /cmd?move=W
 *      applies movement command W/A/S/D
 *
 * - GET /
 *      returns a small HTML viewer
 *
 * The server is implemented manually using TcpListener to avoid HttpListener
 * permission issues on Windows.
 */

public class HttpMjpegSnapshotServer : MonoBehaviour
{
    [Header("Dependency (same Camera GameObject)")]
    public JPEGCameraCapturerImproved capturer;

    [Header("HTTP server")]
    public int listenPort = 8080;

    [Header("Default image settings")]
    [Min(16)] public int defaultWidth = 360;
    [Min(16)] public int defaultHeight = 240;

    [Range(1, 100)]
    public int defaultQuality = 70;

    [Range(1, 60)]
    public int fps = 10;

    [Header("Exercise 4 - Optional movement")]
    public Transform playerToMove;
    public float moveSpeed = 3.0f;
    public float turnSpeed = 90.0f;

    [Header("Queue")]
    public int maxQueue = 20;

    private TcpListener _listener;
    private CancellationTokenSource _cts;

    private readonly object _captureQueueLock = new object();
    private readonly object _moveQueueLock = new object();

    private readonly Queue<CaptureJob> _captureQueue = new Queue<CaptureJob>();
    private readonly Queue<RequestParams> _moveQueue = new Queue<RequestParams>();

    private bool _processingCapture = false;

    private struct RequestParams
    {
        public int w;
        public int h;
        public int q;
        public int fps;
        public string move;
    }

    private class CaptureJob
    {
        public RequestParams parameters;
        public TaskCompletionSource<byte[]> completion;
    }

    private class HttpRequest
    {
        public string method;
        public string path;
        public string query;
    }

    private void Start()
    {
        if (capturer == null)
            capturer = GetComponent<JPEGCameraCapturerImproved>();

        if (capturer == null)
        {
            Debug.LogError("JPEGCameraCapturerImproved not found. Add it to the same Camera GameObject.");
            enabled = false;
            return;
        }

        StartHttpServer();

        Debug.Log($"HTTP MJPG server listening on http://127.0.0.1:{listenPort}/");
        Debug.Log($"Snapshot URL: http://127.0.0.1:{listenPort}/snapshot?w=360&h=240&q=70&fps=10");
        Debug.Log($"MJPG URL: http://127.0.0.1:{listenPort}/mjpg?w=360&h=240&q=70&fps=10");
    }

    private void Update()
    {
        ProcessPendingMovementCommands();

        if (_processingCapture)
            return;

        CaptureJob job = null;

        lock (_captureQueueLock)
        {
            if (_captureQueue.Count > 0)
                job = _captureQueue.Dequeue();
        }

        if (job != null)
            StartCoroutine(ProcessCaptureJob(job));
    }

    private void ProcessPendingMovementCommands()
    {
        int processed = 0;

        while (processed < 20)
        {
            RequestParams parameters;
            bool hasCommand = false;

            lock (_moveQueueLock)
            {
                if (_moveQueue.Count > 0)
                {
                    parameters = _moveQueue.Dequeue();
                    hasCommand = true;
                }
                else
                {
                    parameters = DefaultParams();
                }
            }

            if (!hasCommand)
                break;

            ApplyMovement(parameters);
            processed++;
        }
    }

    private IEnumerator ProcessCaptureJob(CaptureJob job)
    {
        _processingCapture = true;

        fps = job.parameters.fps;

        ApplyMovement(job.parameters);

        capturer.resWidth = job.parameters.w;
        capturer.resHeight = job.parameters.h;
        capturer.jpgQuality = job.parameters.q;

        capturer.RequestCapture();

        float t0 = Time.realtimeSinceStartup;
        float timeoutSec = 1.0f;

        while (capturer.IsCaptureEnable &&
               (Time.realtimeSinceStartup - t0) < timeoutSec)
        {
            yield return null;
        }

        if (capturer.IsCaptureEnable)
        {
            capturer.IsCaptureEnable = false;
            job.completion.TrySetResult(Encoding.UTF8.GetBytes("NO_FRAME"));
            _processingCapture = false;
            yield break;
        }

        byte[] jpg = capturer.jpg;

        if (jpg == null || jpg.Length == 0)
        {
            job.completion.TrySetResult(Encoding.UTF8.GetBytes("NO_FRAME"));
            _processingCapture = false;
            yield break;
        }

        job.completion.TrySetResult(jpg);

        _processingCapture = false;
    }

    private void StartHttpServer()
    {
        _cts = new CancellationTokenSource();

        _listener = new TcpListener(IPAddress.Loopback, listenPort);
        _listener.Start();

        _ = Task.Run(() => AcceptLoop(_cts.Token));
    }

    private async Task AcceptLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client = null;

            try
            {
                client = await _listener.AcceptTcpClientAsync();
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleClient(client, token));
        }
    }

    private async Task HandleClient(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            client.NoDelay = true;

            NetworkStream stream = client.GetStream();

            HttpRequest request = null;

            try
            {
                request = await ReadHttpRequestAsync(stream, token);
            }
            catch
            {
                return;
            }

            if (request == null)
                return;

            if (request.method != "GET")
            {
                await WriteTextResponseAsync(stream, 405, "Method Not Allowed", "Only GET is supported.", token);
                return;
            }

            if (request.path == "/" || request.path == "/index.html")
            {
                await WriteHtmlPageAsync(stream, token);
                return;
            }

            if (request.path == "/snapshot")
            {
                RequestParams parameters;
                string error;

                if (!TryParseQuery(request.query, out parameters, out error))
                {
                    await WriteTextResponseAsync(stream, 400, "Bad Request", "BAD_REQUEST;reason=" + error, token);
                    return;
                }

                byte[] payload = await EnqueueCaptureAsync(parameters);

                if (IsJpeg(payload))
                {
                    await WriteHttpResponseAsync(stream, 200, "OK", "image/jpeg", payload, token);
                }
                else
                {
                    string text = Encoding.UTF8.GetString(payload);
                    await WriteTextResponseAsync(stream, 503, "Service Unavailable", text, token);
                }

                return;
            }

            if (request.path == "/mjpg")
            {
                RequestParams parameters;
                string error;

                if (!TryParseQuery(request.query, out parameters, out error))
                {
                    await WriteTextResponseAsync(stream, 400, "Bad Request", "BAD_REQUEST;reason=" + error, token);
                    return;
                }

                await WriteMjpegStreamAsync(stream, parameters, token);
                return;
            }

            if (request.path == "/cmd")
            {
                RequestParams parameters;
                string error;

                if (!TryParseQuery(request.query, out parameters, out error))
                {
                    await WriteTextResponseAsync(stream, 400, "Bad Request", "BAD_REQUEST;reason=" + error, token);
                    return;
                }

                EnqueueMovement(parameters);

                await WriteTextResponseAsync(stream, 200, "OK", "OK;move=" + parameters.move, token);
                return;
            }

            await WriteTextResponseAsync(stream, 404, "Not Found", "Not found.", token);
        }
    }

    private Task<byte[]> EnqueueCaptureAsync(RequestParams parameters)
    {
        TaskCompletionSource<byte[]> completion = new TaskCompletionSource<byte[]>();

        CaptureJob job = new CaptureJob();
        job.parameters = parameters;
        job.completion = completion;

        lock (_captureQueueLock)
        {
            if (_captureQueue.Count >= maxQueue)
            {
                completion.TrySetResult(Encoding.UTF8.GetBytes("SERVER_BUSY"));
            }
            else
            {
                _captureQueue.Enqueue(job);
            }
        }

        return completion.Task;
    }

    private void EnqueueMovement(RequestParams parameters)
    {
        lock (_moveQueueLock)
        {
            if (_moveQueue.Count >= maxQueue)
                _moveQueue.Dequeue();

            _moveQueue.Enqueue(parameters);
        }
    }

    private async Task WriteMjpegStreamAsync(NetworkStream stream, RequestParams parameters, CancellationToken token)
    {
        string header =
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: multipart/x-mixed-replace; boundary=frame\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Pragma: no-cache\r\n" +
            "Connection: close\r\n" +
            "\r\n";

        await WriteAsciiAsync(stream, header, token);

        int delayMs = Mathf.RoundToInt(1000.0f / Mathf.Max(1, parameters.fps));

        while (!token.IsCancellationRequested)
        {
            byte[] jpg = await EnqueueCaptureAsync(parameters);

            if (IsJpeg(jpg))
            {
                string partHeader =
                    "--frame\r\n" +
                    "Content-Type: image/jpeg\r\n" +
                    "Content-Length: " + jpg.Length + "\r\n" +
                    "\r\n";

                try
                {
                    await WriteAsciiAsync(stream, partHeader, token);
                    await stream.WriteAsync(jpg, 0, jpg.Length, token);
                    await WriteAsciiAsync(stream, "\r\n", token);
                }
                catch
                {
                    break;
                }
            }

            try
            {
                await Task.Delay(delayMs, token);
            }
            catch
            {
                break;
            }
        }
    }

    private async Task WriteHtmlPageAsync(NetworkStream stream, CancellationToken token)
    {
        string html =
@"<!doctype html>
<html>
<head>
    <meta charset=""utf-8"">
    <title>Unity HTTP MJPG Viewer</title>
    <style>
        body { font-family: Arial, sans-serif; background: #202020; color: white; }
        img { border: 2px solid white; max-width: 95vw; }
        code { color: #99ff99; }
    </style>
</head>
<body>
    <h1>Unity HTTP MJPG Viewer</h1>
    <p>Usa <code>W/A/S/D</code> para mover. Pulsa las teclas con esta página seleccionada.</p>
    <p>Stream: <code>/mjpg?w=360&h=240&q=70&fps=10</code></p>
    <img src=""/mjpg?w=360&h=240&q=70&fps=10"" />

    <script>
        document.addEventListener('keydown', function(e) {
            const k = e.key.toUpperCase();
            if (k === 'W' || k === 'A' || k === 'S' || k === 'D') {
                fetch('/cmd?move=' + k).catch(function(err) {});
            }
        });
    </script>
</body>
</html>";

        byte[] body = Encoding.UTF8.GetBytes(html);
        await WriteHttpResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", body, token);
    }

    private static async Task<HttpRequest> ReadHttpRequestAsync(NetworkStream stream, CancellationToken token)
    {
        List<byte> buffer = new List<byte>();
        byte[] one = new byte[1];

        while (buffer.Count < 8192)
        {
            int n = await stream.ReadAsync(one, 0, 1, token);

            if (n <= 0)
                return null;

            buffer.Add(one[0]);

            int count = buffer.Count;

            if (count >= 4 &&
                buffer[count - 4] == '\r' &&
                buffer[count - 3] == '\n' &&
                buffer[count - 2] == '\r' &&
                buffer[count - 1] == '\n')
            {
                break;
            }
        }

        string requestText = Encoding.ASCII.GetString(buffer.ToArray());
        string[] lines = requestText.Split(new string[] { "\r\n" }, StringSplitOptions.None);

        if (lines.Length == 0)
            return null;

        string firstLine = lines[0];
        string[] parts = firstLine.Split(' ');

        if (parts.Length < 2)
            return null;

        string method = parts[0].Trim().ToUpperInvariant();
        string url = parts[1].Trim();

        string path = url;
        string query = "";

        int qIndex = url.IndexOf('?');

        if (qIndex >= 0)
        {
            path = url.Substring(0, qIndex);
            query = url.Substring(qIndex + 1);
        }

        HttpRequest request = new HttpRequest();
        request.method = method;
        request.path = path;
        request.query = query;

        return request;
    }

    private async Task WriteHttpResponseAsync(
        NetworkStream stream,
        int statusCode,
        string statusText,
        string contentType,
        byte[] body,
        CancellationToken token)
    {
        if (body == null)
            body = new byte[0];

        string header =
            "HTTP/1.1 " + statusCode + " " + statusText + "\r\n" +
            "Content-Type: " + contentType + "\r\n" +
            "Content-Length: " + body.Length + "\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Connection: close\r\n" +
            "\r\n";

        await WriteAsciiAsync(stream, header, token);
        await stream.WriteAsync(body, 0, body.Length, token);
    }

    private async Task WriteTextResponseAsync(
        NetworkStream stream,
        int statusCode,
        string statusText,
        string text,
        CancellationToken token)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        await WriteHttpResponseAsync(stream, statusCode, statusText, "text/plain; charset=utf-8", body, token);
    }

    private static Task WriteAsciiAsync(NetworkStream stream, string text, CancellationToken token)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        return stream.WriteAsync(bytes, 0, bytes.Length, token);
    }

    private RequestParams DefaultParams()
    {
        RequestParams parameters = new RequestParams();
        parameters.w = defaultWidth;
        parameters.h = defaultHeight;
        parameters.q = defaultQuality;
        parameters.fps = fps;
        parameters.move = "";
        return parameters;
    }

    private bool TryParseQuery(string query, out RequestParams parameters, out string error)
    {
        parameters = DefaultParams();
        error = "";

        if (query == null)
            return true;

        string clean = query.Trim();

        if (clean.Length == 0)
            return true;

        clean = clean.Replace(";", "&");

        string[] parts = clean.Split('&');

        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i].Trim();

            if (part.Length == 0)
                continue;

            string[] kv = part.Split(new char[] { '=' }, 2);

            if (kv.Length != 2)
            {
                error = "bad_token_" + part;
                return false;
            }

            string key = Uri.UnescapeDataString(kv[0].Trim()).ToLowerInvariant();
            string value = Uri.UnescapeDataString(kv[1].Trim().Replace("+", " "));

            if (key == "move" || key == "cmd")
            {
                parameters.move = value;
                continue;
            }

            int number;

            if (!int.TryParse(value, out number))
            {
                error = "not_int_" + key;
                return false;
            }

            if (key == "w" || key == "width")
            {
                parameters.w = number;
            }
            else if (key == "h" || key == "height")
            {
                parameters.h = number;
            }
            else if (key == "q" || key == "quality")
            {
                parameters.q = number;
            }
            else if (key == "fps")
            {
                parameters.fps = number;
            }
            else
            {
                error = "unknown_key_" + key;
                return false;
            }
        }

        parameters.w = ClampInt(parameters.w, 16, 1280);
        parameters.h = ClampInt(parameters.h, 16, 720);
        parameters.q = ClampInt(parameters.q, 1, 100);
        parameters.fps = ClampInt(parameters.fps, 1, 60);

        if (parameters.move == null)
            parameters.move = "";

        return true;
    }

    private void ApplyMovement(RequestParams parameters)
    {
        if (playerToMove == null)
            return;

        if (string.IsNullOrEmpty(parameters.move))
            return;

        string move = parameters.move.ToUpperInvariant();

        float dt = 1.0f / Mathf.Max(1, parameters.fps);

        for (int i = 0; i < move.Length; i++)
        {
            char c = move[i];

            if (c == 'W')
            {
                playerToMove.Translate(Vector3.forward * moveSpeed * dt, Space.Self);
            }
            else if (c == 'S')
            {
                playerToMove.Translate(Vector3.back * moveSpeed * dt, Space.Self);
            }
            else if (c == 'A')
            {
                playerToMove.Rotate(Vector3.up, -turnSpeed * dt, Space.Self);
            }
            else if (c == 'D')
            {
                playerToMove.Rotate(Vector3.up, turnSpeed * dt, Space.Self);
            }
        }
    }

    private static bool IsJpeg(byte[] payload)
    {
        if (payload == null || payload.Length < 2)
            return false;

        return payload[0] == 0xFF && payload[1] == 0xD8;
    }

    private static int ClampInt(int value, int min, int max)
    {
        if (value < min)
            return min;

        if (value > max)
            return max;

        return value;
    }

    private void OnDestroy()
    {
        try
        {
            if (_cts != null)
                _cts.Cancel();
        }
        catch
        {
        }

        try
        {
            if (_listener != null)
                _listener.Stop();
        }
        catch
        {
        }
    }
}