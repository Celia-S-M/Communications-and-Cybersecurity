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
 * UdpJpegSnapshotServer (localhost)
 * --------------------------------
 * A minimal UDP request/response server:
 * - The server keeps an updated "latest JPEG" from the Unity camera.
 * - Any incoming UDP datagram triggers a reply:
 *      reply = current snapshot JPEG bytes
 *
 * Intended usage in class:
 * - Demonstrate UDP as message-oriented transport.
 * - Show limitations: datagram size, fragmentation, and loss.
 *
 * IMPORTANT NOTE ABOUT IMAGE SIZE AND UDP PACKETS:
 * - This implementation sends the entire JPEG in ONE UDP datagram (one Send()).
 * - If the JPEG is larger than what the network path can carry as a single datagram,
 *   the IP layer may fragment it. On real networks, if any fragment is lost,
 *   the whole datagram is lost (the receiver gets nothing for that frame).
 * - There is also a practical maximum UDP payload (~65 KB). Larger than that
 *   may fail to send or be dropped.
 * - In localhost tests (127.0.0.1), you may not notice fragmentation problems,
 *   but the design is not robust for general networks.
 *
 * For robustness, students can later implement application-layer fragmentation:
 * frameId, chunkId, chunkCount, etc.
 */

public class UdpJpegSnapshotServer : MonoBehaviour
{
    [Header("Dependency (same Camera GameObject)")]
    public JPEGCameraCapturerImproved capturer;

    [Header("Capture update rate")]
    [Range(1, 60)]
    public int fps = 10;

    [Header("UDP server (localhost)")]
    public int listenPort = 5000;

    [Header("Exercise 4 - Optional movement")]
    public Transform playerToMove;
    public float moveSpeed = 3.0f;
    public float turnSpeed = 90.0f;

    private UdpClient _udp;
    private CancellationTokenSource _cts;

    private readonly object _queueLock = new object();
    private readonly object _udpLock = new object();

    private Queue<SnapshotRequest> _pendingRequests = new Queue<SnapshotRequest>();

    private bool _processingRequest = false;

    private struct RequestParams
    {
        public int w;
        public int h;
        public int q;
        public int fps;
        public string move;
    }

    private class SnapshotRequest
    {
        public IPEndPoint remoteEndPoint;
        public RequestParams parameters;
        public string rawMessage;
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

        StartUdpServer();

        Debug.Log($"UDP JPEG snapshot server listening on 127.0.0.1:{listenPort}");
    }

    private void Update()
    {
        if (_processingRequest)
            return;

        SnapshotRequest request = null;

        lock (_queueLock)
        {
            if (_pendingRequests.Count > 0)
                request = _pendingRequests.Dequeue();
        }

        if (request != null)
            StartCoroutine(ProcessRequest(request));
    }

    private IEnumerator ProcessRequest(SnapshotRequest request)
    {
        _processingRequest = true;

        fps = request.parameters.fps;

        ApplyMovement(request.parameters);

        capturer.resWidth = request.parameters.w;
        capturer.resHeight = request.parameters.h;
        capturer.jpgQuality = request.parameters.q;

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
            SendText("NO_FRAME", request.remoteEndPoint);
            _processingRequest = false;
            yield break;
        }

        byte[] jpg = capturer.jpg;

        if (jpg == null || jpg.Length == 0)
        {
            SendText("NO_FRAME", request.remoteEndPoint);
            _processingRequest = false;
            yield break;
        }

        if (jpg.Length > 65000)
        {
            SendText("TOO_LARGE;bytes=" + jpg.Length, request.remoteEndPoint);
            _processingRequest = false;
            yield break;
        }

        SendBytes(jpg, request.remoteEndPoint);

        _processingRequest = false;
    }

    private void StartUdpServer()
    {
        _cts = new CancellationTokenSource();

        // Bind to localhost only (for class tests).
        _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, listenPort));

        _ = Task.Run(() => ReceiveLoop(_cts.Token));
    }

    private async Task ReceiveLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult rx;

            try
            {
                rx = await _udp.ReceiveAsync();
            }
            catch
            {
                break; // socket closed
            }

            // The request is "anything"; we decode to string only for debugging.
            string req = "(non-utf8)";

            try
            {
                req = Encoding.UTF8.GetString(rx.Buffer);
            }
            catch
            {
            }

            RequestParams parameters;
            string error;

            if (!TryParseRequest(req, out parameters, out error))
            {
                SendText("BAD_REQUEST;reason=" + error, rx.RemoteEndPoint);
                continue;
            }

            SnapshotRequest request = new SnapshotRequest();
            request.remoteEndPoint = rx.RemoteEndPoint;
            request.parameters = parameters;
            request.rawMessage = req;

            lock (_queueLock)
            {
                _pendingRequests.Enqueue(request);
            }
        }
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

        parameters.w = ClampInt(parameters.w, 16, 800);
        parameters.h = ClampInt(parameters.h, 16, 600);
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

    private void SendBytes(byte[] payload, IPEndPoint endpoint)
    {
        try
        {
            lock (_udpLock)
            {
                if (_udp != null)
                    _udp.Send(payload, payload.Length, endpoint);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"UDP send failed (jpg bytes={payload.Length}). Reason: {e.Message}");
        }
    }

    private void SendText(string text, IPEndPoint endpoint)
    {
        byte[] msg = Encoding.UTF8.GetBytes(text);

        try
        {
            lock (_udpLock)
            {
                if (_udp != null)
                    _udp.Send(msg, msg.Length, endpoint);
            }
        }
        catch
        {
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
            _cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            _udp?.Close();
        }
        catch
        {
        }
    }
}