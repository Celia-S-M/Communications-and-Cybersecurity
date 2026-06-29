# Communications and Cybersecurity

This project implements a communication system between **Unity** and an external client for capturing images from a Unity camera and transmitting them through different network protocols.

The project includes three communication versions:

1. **UDP version**: sends JPEG snapshots using UDP datagrams.
2. **TCP version**: sends JPEG snapshots using a reliable TCP connection.
3. **HTTP/MJPG version**: streams JPEG images through an HTTP MJPG stream that can be viewed in a web browser.

The system allows an external client to request camera snapshots from Unity while specifying parameters such as image width, image height, JPEG quality, and frame rate. It also includes remote movement control using the **W/A/S/D** keys.

---

## Objectives

The main objectives of this project are:

- Capture images from a Unity camera.
- Encode the captured image as JPEG.
- Send the JPEG image to an external client.
- Implement communication using UDP, TCP, and HTTP/MJPG.
- Allow the client to configure capture parameters:
  - Width.
  - Height.
  - JPEG quality.
  - FPS.
- Send movement commands from the client to Unity.
- Compare the behaviour of the three communication protocols.

---

## Technologies Used

### Unity

- Unity Engine.
- C#.
- Camera.
- RenderTexture.
- Texture2D.
- JPEG encoding with `EncodeToJPG()`.

### Python

- Python 3.
- OpenCV.
- NumPy.
- Sockets.

### Communication Protocols

- UDP.
- TCP.
- HTTP.
- MJPG.

---

## Main Scripts

### `JPEGCameraCapturerImproved.cs`

This script captures an image from a Unity camera and encodes it as a JPEG byte array.

Main features:

- On-demand camera capture.
- Pixel reading after `WaitForEndOfFrame`.
- Reuse of `RenderTexture` and `Texture2D`.
- Output as a JPEG `byte[]`.

This script is used by all three communication versions.

---

### `UdpJpegSnapshotServer.cs`

This script implements a UDP server in Unity.

The client sends a UDP datagram to Unity, and Unity responds with a JPEG snapshot.

Example request:

```text
w=360;h=240;q=70;fps=10;move=W
```

Parameters:

| Parameter | Description |
|---|---|
| `w` | Image width |
| `h` | Image height |
| `q` | JPEG quality |
| `fps` | Capture frame rate |
| `move` | Movement command |

Movement commands:

| Key | Action |
|---|---|
| `W` | Move forward |
| `S` | Move backward |
| `A` | Turn left |
| `D` | Turn right |

UDP is simple and fast, but it is limited by packet size and does not guarantee delivery.

---

### `TcpJpegSnapshotServer.cs`

This script implements a TCP server in Unity.

Unlike UDP, TCP provides reliable and ordered communication. Since TCP is a byte stream and does not preserve message boundaries, this version adds a small framing protocol.

TCP response format:

```text
[4-byte image size] + [JPEG image bytes]
```

Workflow:

1. Python connects to Unity using TCP.
2. Python sends a request line ending with `\n`.
3. Unity parses the request.
4. Unity captures a JPEG image.
5. Unity sends the image size using 4 bytes.
6. Unity sends the JPEG image bytes.

Example request:

```text
w=360;h=240;q=70;fps=10;move=W
```

This version is more reliable than UDP and supports larger images.

---

### `HttpMjpegSnapshotServer.cs`

This script implements an HTTP/MJPG server in Unity.

It allows the camera stream to be viewed directly from a web browser.

Available endpoints:

```text
/
```

Displays a simple HTML viewer.

```text
/snapshot?w=360&h=240&q=70&fps=10
```

Returns a single JPEG image.

```text
/mjpg?w=360&h=240&q=70&fps=10
```

Returns a continuous MJPG stream.

```text
/cmd?move=W
```

Sends a movement command to Unity.

Example browser URL:

```text
http://127.0.0.1:8080/
```

---

## Python Setup on Windows

Open PowerShell in the project folder:

```powershell
cd .\Desktop\UDPUnity\
```

Create a virtual environment:

```powershell
py -m venv .venv
```

Activate the virtual environment:

```powershell
.venv\Scripts\activate
```

Upgrade pip:

```powershell
python -m pip install --upgrade pip
```

Install dependencies:

```powershell
python -m pip install numpy opencv-python
```

---

## Running the UDP Version

In Unity:

1. Open the scene `P2_UDP`.
2. Use port `5000`.
3. Press Play.

Run the Python client:

```powershell
python udp_client_viewer_ej4.py --w 360 --h 240 --q 70 --fps 10
```

Test with a smaller resolution:

```powershell
python udp_client_viewer_ej4.py --w 160 --h 120 --q 60 --fps 5
```

---

## Running the TCP Version

In Unity:
1. Open the scene `P2_TCP`.
2. Use port `5001`.
3. Press Play.

Run the Python client:

```powershell
python tcp_client_viewer.py --w 360 --h 240 --q 70 --fps 10
```

Test with a smaller resolution:

```powershell
python tcp_client_viewer.py --w 160 --h 120 --q 60 --fps 5
```

If everything works correctly, Unity should display logs similar to:

```text
TCP request received: w=360;h=240;q=70;fps=10;move=
TCP captured jpg bytes: 4969
```

---

## Running the HTTP/MJPG Version

In Unity:

1. Open the scene `P2_HTTP`.
2. Use port `8080`.
3. Press Play.

Open the following URL in a browser:

```text
http://127.0.0.1:8080/
```

Direct MJPG stream:

```text
http://127.0.0.1:8080/mjpg?w=360&h=240&q=70&fps=10
```

Single JPEG snapshot:

```text
http://127.0.0.1:8080/snapshot?w=360&h=240&q=70&fps=10
```

Movement command example:

```text
http://127.0.0.1:8080/cmd?move=W
```

---

## Movement Control

The object can be controlled using the following keys:

| Key | Action |
|---|---|
| `W` | Move forward |
| `S` | Move backward |
| `A` | Turn left |
| `D` | Turn right |
| `Q` | Quit the Python client |

In the Python clients, movement commands are sent through the request string.

In the HTTP/MJPG version, movement commands are sent using the `/cmd` endpoint.

---

## Protocol Comparison

### UDP

UDP is the simplest protocol used in this project. The client sends a request, and Unity replies with a JPEG image in a single datagram.

Advantages:

- Simple implementation.
- Low latency.
- No connection setup.
- Good for local testing.
- Useful for understanding datagram-based communication.

Disadvantages:

- No delivery guarantee.
- No ordering guarantee.
- Limited practical packet size.
- Large JPEG images may be lost or fail to send.
- Not reliable for real networks without fragmentation/reassembly.

Recommended use:

- Localhost testing.
- Small images.
- Simple request/response demonstrations.

---

### TCP

TCP uses a persistent connection between Python and Unity. Each JPEG image is sent with a 4-byte length header followed by the JPEG bytes.

Advantages:

- Reliable communication.
- Ordered delivery.
- Supports larger images than UDP.
- Avoids UDP packet loss problems.
- Better suited for continuous image transfer.

Disadvantages:

- More complex implementation.
- Requires a framing protocol.
- Can introduce more latency than UDP.
- If the network is slow, frames may accumulate.

Recommended use:

- Reliable Python client communication.
- Remote control where image integrity matters.
- Larger image snapshots.

---

### HTTP/MJPG

HTTP/MJPG allows the Unity camera stream to be viewed directly in a web browser. The server sends a continuous multipart stream of JPEG images.

Advantages:

- Easy to test.
- Can be viewed directly from a browser.
- No Python client required for visualization.
- Useful for demos and debugging.
- Provides simple endpoints such as `/snapshot`, `/mjpg`, and `/cmd`.

Disadvantages:

- Less efficient than real video streaming protocols.
- Each frame is an independent JPEG image.
- Can consume more bandwidth.
- Higher latency than UDP.
- Not optimized for professional real-time video.

Recommended use:

- Browser-based visualization.
- Simple remote monitoring.
- Demonstrations.
- Debugging.

---

## Comparison Table

| Feature | UDP | TCP | HTTP/MJPG |
|---|---|---|---|
| Communication type | Connectionless | Connection-oriented | HTTP request/response or stream |
| Reliability | Low | High | High, because it uses TCP |
| Packet ordering | Not guaranteed | Guaranteed | Guaranteed |
| Latency | Very low | Medium | Medium/high |
| Complexity | Low | Medium | Medium/high |
| Browser support | No | Not directly | Yes |
| Suitable for large images | No | Yes | Yes |
| Risk of data loss | High | Low | Low |
| Best use case | Fast local tests | Reliable Python client | Browser visualization |

---

## Conclusions

This project demonstrates three different approaches for transmitting Unity camera images to an external client.

UDP is the fastest and simplest option, but it is limited by packet size and lack of reliability. It is suitable for simple local tests and small images.

TCP provides a more reliable solution because it guarantees ordered delivery. However, it requires additional framing to separate each JPEG image inside the byte stream.

HTTP/MJPG is the most convenient option for visualization because it can be opened directly in a web browser. Although it is not as efficient as real video streaming protocols, it is very useful for demonstrations, debugging, and simple remote monitoring.

Overall, the comparison shows how the choice of protocol affects reliability, latency, complexity, and usability in a real-time image transmission system.

---
