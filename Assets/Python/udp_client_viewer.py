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


def main():
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.settimeout(SOCKET_TIMEOUT_S)

    print(f"Requesting UDP JPEG snapshots from {SERVER_IP}:{SERVER_PORT}")
    print("Press 'q' in the image window to quit.")

    while True:
        # 1) Send request
        try:
            sock.sendto(REQUEST_PAYLOAD, (SERVER_IP, SERVER_PORT))
        except OSError as e:
            print(f"sendto failed: {e}")
            break

        # 2) Receive response datagram
        try:
            data, _ = sock.recvfrom(RECV_MAX)
        except socket.timeout:
            print("timeout waiting for reply")
            time.sleep(SLEEP_S)
            continue
        except OSError as e:
            print(f"recvfrom failed: {e}")
            break

        if data == b"NO_FRAME":
            # Server has not produced a snapshot yet.
            time.sleep(SLEEP_S)
            continue

        # 3) Decode JPEG -> image
        arr = np.frombuffer(data, dtype=np.uint8)
        img = cv2.imdecode(arr, cv2.IMREAD_COLOR)

        if img is None:
            print(f"decode failed (received {len(data)} bytes)")
            time.sleep(SLEEP_S)
            continue

        cv2.imshow("UDP JPEG Snapshot", img)

        # 4) Handle UI events
        key = cv2.waitKey(1) & 0xFF

        if key == ord('q'):
            break

        time.sleep(SLEEP_S)

    sock.close()
    cv2.destroyAllWindows()


if __name__ == "__main__":
    main()