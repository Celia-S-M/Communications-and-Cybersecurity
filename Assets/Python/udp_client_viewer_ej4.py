import argparse
import socket
import time

import numpy as np
import cv2


# -----------------------------
# UDP client configuration
# -----------------------------
SERVER_IP = "127.0.0.1"
SERVER_PORT = 5000

# Any payload works (the server treats "anything" as a request)
REQUEST_PAYLOAD = b"snapshot"

# UDP practical maximum payload for IPv4 is 65507 bytes.
# We use a slightly larger recv buffer, but the received datagram is still limited by UDP.
RECV_MAX = 65535

SOCKET_TIMEOUT_S = 1.0

# How often we request a new snapshot (client-side pacing)
TARGET_FPS = 10
SLEEP_S = 1.0 / TARGET_FPS


def build_request(width, height, quality, fps, move):
    request = f"w={width};h={height};q={quality};fps={fps};move={move}"
    return request.encode("utf-8")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--ip", default=SERVER_IP)
    parser.add_argument("--port", type=int, default=SERVER_PORT)
    parser.add_argument("--w", type=int, default=360)
    parser.add_argument("--h", type=int, default=240)
    parser.add_argument("--q", type=int, default=70)
    parser.add_argument("--fps", type=int, default=TARGET_FPS)

    args = parser.parse_args()

    args.w = max(16, min(args.w, 800))
    args.h = max(16, min(args.h, 600))
    args.q = max(1, min(args.q, 100))
    args.fps = max(1, min(args.fps, 60))

    sleep_s = 1.0 / args.fps

    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.settimeout(SOCKET_TIMEOUT_S)

    print(f"Requesting UDP JPEG snapshots from {args.ip}:{args.port}")
    print("Press 'q' in the image window to quit.")
    print("Use W/A/S/D to move if playerToMove is assigned in Unity.")

    move = ""
    last_time = time.perf_counter()
    measured_fps = 0.0

    while True:
        loop_start = time.perf_counter()

        # 1) Send request
        try:
            REQUEST_PAYLOAD = build_request(args.w, args.h, args.q, args.fps, move)
            sock.sendto(REQUEST_PAYLOAD, (args.ip, args.port))
        except OSError as e:
            print(f"sendto failed: {e}")
            break

        # 2) Receive response datagram
        try:
            data, _ = sock.recvfrom(RECV_MAX)
        except socket.timeout:
            print("timeout waiting for reply")
            move = ""
            time.sleep(sleep_s)
            continue
        except OSError as e:
            print(f"recvfrom failed: {e}")
            break

        if data == b"NO_FRAME":
            # Server has not produced a snapshot yet.
            move = ""
            time.sleep(sleep_s)
            continue

        if data.startswith(b"BAD_REQUEST") or data.startswith(b"TOO_LARGE"):
            print(data.decode("utf-8", errors="replace"))
            move = ""
            time.sleep(sleep_s)
            continue

        # 3) Decode JPEG -> image
        arr = np.frombuffer(data, dtype=np.uint8)
        img = cv2.imdecode(arr, cv2.IMREAD_COLOR)

        if img is None:
            print(f"decode failed (received {len(data)} bytes)")
            move = ""
            time.sleep(sleep_s)
            continue

        now = time.perf_counter()
        dt = now - last_time
        last_time = now

        if dt > 0:
            measured_fps = 1.0 / dt

        text = (
            f"{img.shape[1]}x{img.shape[0]} "
            f"q={args.q} "
            f"bytes={len(data)} "
            f"fps={measured_fps:.1f} "
            f"move={move}"
        )

        cv2.putText(
            img,
            text,
            (10, 25),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.6,
            (255, 255, 255),
            2,
        )

        cv2.imshow("UDP JPEG Snapshot", img)

        # 4) Handle UI events
        key = cv2.waitKey(1) & 0xFF

        move = ""

        if key == ord('q') or key == 27:
            break

        if key == ord('w'):
            move = "W"
        elif key == ord('a'):
            move = "A"
        elif key == ord('s'):
            move = "S"
        elif key == ord('d'):
            move = "D"

        elapsed = time.perf_counter() - loop_start

        if elapsed < sleep_s:
            time.sleep(sleep_s - elapsed)

    sock.close()
    cv2.destroyAllWindows()


if __name__ == "__main__":
    main()