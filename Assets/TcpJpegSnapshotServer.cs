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
 * TcpJpegSnapshotServer
 * ---------------------
 * Second version of the JPEG snapshot server, now using TCP.
 *
 * Main differences compared with UDP:
 * - TCP is connection-oriented.
 * - TCP guarantees ordered delivery.
 * - TCP does not preserve message boundaries, so we add a small framing protocol:
 *      request:  UTF-8 line ending with '\n'
 *      response: 4-byte big-endian length + JPEG bytes
 *
 * The Unity API is still used only from the Unity main thread.
 */

public class TcpJpegSnapshotServer : MonoBehaviour
{
    [Header("Dependency (same Camera GameObject)")]
    public JPEGCameraCapturerImproved capturer;

    [Header("TCP server")]
    public int listenPort = 5001;

    [Header("Default capture update rate")]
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

    private readonly object _queueLock = new object();
    private readonly Queue<CaptureJob> _pendingRequests = new Queue<CaptureJob>();

    private bool _processingRequest = false;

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

        StartTcpServer();

        Debug.Log($"TCP JPEG snapshot server listening on 127.0.0.1:{listenPort}");
    }

    private void Update()
    {
        if (_processingRequest)
            return;

        CaptureJob job = null;

        lock (_queueLock)
        {
            if (_pendingRequests.Count > 0)
                job = _pendingRequests.Dequeue();
        }

        if (job != null)
            StartCoroutine(ProcessCaptureJob(job));
    }

    private IEnumerator ProcessCaptureJob(CaptureJob job)
    {
        _processingRequest = true;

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
            _processingRequest = false;
            yield break;
        }

        byte[] jpg = capturer.jpg;

        if (jpg == null || jpg.Length == 0)
        {
            job.completion.TrySetResult(Encoding.UTF8.GetBytes("NO_FRAME"));
            _processingRequest = false;
            yield break;
        }

        job.completion.TrySetResult(jpg);

        _processingRequest = false;
    }

    private void StartTcpServer()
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

            while (!token.IsCancellationRequested && client.Connected)
            {
                string requestLine;

                try
                {
                    requestLine = await ReadLineAsync(stream, token);
                }
                catch
                {
                    break;
                }

                if (requestLine == null)
                    break;

                RequestParams parameters;
                string error;

                if (!TryParseRequest(requestLine, out parameters, out error))
                {
                    byte[] badRequest = Encoding.UTF8.GetBytes("BAD_REQUEST;reason=" + error);
                    await WriteFramedPayloadAsync(stream, badRequest, token);
                    continue;
                }

                byte[] payload;

                try
                {
                    payload = await EnqueueCaptureAsync(parameters);
                }
                catch
                {
                    break;
                }

                try
                {
                    await WriteFramedPayloadAsync(stream, payload, token);
                }
                catch
                {
                    break;
                }
            }
        }
    }

    private Task<byte[]> EnqueueCaptureAsync(RequestParams parameters)
    {
        TaskCompletionSource<byte[]> completion = new TaskCompletionSource<byte[]>();

        CaptureJob job = new CaptureJob();
        job.parameters = parameters;
        job.completion = completion;

        lock (_queueLock)
        {
            if (_pendingRequests.Count >= maxQueue)
            {
                completion.TrySetResult(Encoding.UTF8.GetBytes("SERVER_BUSY"));
            }
            else
            {
                _pendingRequests.Enqueue(job);
            }
        }

        return completion.Task;
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken token)
    {
        List<byte> bytes = new List<byte>();
        byte[] one = new byte[1];

        while (bytes.Count < 2048)
        {
            int n = await stream.ReadAsync(one, 0, 1, token);

            if (n <= 0)
                return null;

            if (one[0] == (byte)'\n')
                break;

            if (one[0] != (byte)'\r')
                bytes.Add(one[0]);
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static async Task WriteFramedPayloadAsync(NetworkStream stream, byte[] payload, CancellationToken token)
    {
        if (payload == null)
            payload = Encoding.UTF8.GetBytes("NO_FRAME");

        int networkLength = IPAddress.HostToNetworkOrder(payload.Length);
        byte[] header = BitConverter.GetBytes(networkLength);

        await stream.WriteAsync(header, 0, header.Length, token);
        await stream.WriteAsync(payload, 0, payload.Length, token);
    }

    private static bool TryParseRequest(string message, out RequestParams parameters, out string error)
    {
        parameters = new RequestParams();
        parameters.w = 360;
        parameters.h = 240;
        parameters.q = 70;
        parameters.fps = 10;
        parameters.move = "";

        error = "";

        if (message == null)
        {
            error = "empty_message";
            return false;
        }

        string clean = message.Trim();

        if (clean.Length == 0 || clean.Equals("snapshot", StringComparison.OrdinalIgnoreCase))
            return true;

        string[] parts = clean.Split(';');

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

            string key = kv[0].Trim().ToLowerInvariant();
            string value = kv[1].Trim();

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