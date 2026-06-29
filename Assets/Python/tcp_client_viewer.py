import argparse
import socket
import struct
import time
import msvcrt

import cv2
import numpy as np


SERVER_IP = "127.0.0.1"
SERVER_PORT = 5001

RECV_HEADER_SIZE = 4
TARGET_FPS = 10
SOCKET_TIMEOUT_S = 2.0


def build_request(width, height, quality, fps, move):
    # IMPORTANTE: el servidor TCP de Unity espera una linea terminada en \n
    text = f"w={width};h={height};q={quality};fps={fps};move={move}\n"
    return text.encode("utf-8")


def recv_exact(sock, size):
    """
    Lee exactamente 'size' bytes del socket TCP.
    TCP no garantiza que recv() devuelva todo de una vez,
    por eso hay que acumular hasta tener todos los bytes.
    """
    data = b""

    while len(data) < size:
        chunk = sock.recv(size - len(data))

        if not chunk:
            raise ConnectionError("TCP connection closed")

        data += chunk

    return data


def read_console_key():
    """
    Lee W/A/S/D/Q desde la consola de Windows sin bloquear.
    """
    if not msvcrt.kbhit():
        return ""

    key = msvcrt.getch()

    try:
        key = key.decode("utf-8").lower()
    except Exception:
        return ""

    if key == "w":
        return "W"
    if key == "a":
        return "A"
    if key == "s":
        return "S"
    if key == "d":
        return "D"
    if key == "q":
        return "Q"

    return ""


def decode_jpeg(payload):
    arr = np.frombuffer(payload, dtype=np.uint8)
    img = cv2.imdecode(arr, cv2.IMREAD_COLOR)
    return img


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--ip", default=SERVER_IP)
    parser.add_argument("--port", type=int, default=SERVER_PORT)
    parser.add_argument("--w", type=int, default=360)
    parser.add_argument("--h", type=int, default=240)
    parser.add_argument("--q", type=int, default=70)
    parser.add_argument("--fps", type=int, default=TARGET_FPS)

    args = parser.parse_args()

    args.w = max(16, min(args.w, 1280))
    args.h = max(16, min(args.h, 720))
    args.q = max(1, min(args.q, 100))
    args.fps = max(1, min(args.fps, 60))

    sleep_s = 1.0 / args.fps

    print(f"Connecting to TCP JPEG server {args.ip}:{args.port}")
    print("Pulsa W/A/S/D en esta consola para mover.")
    print("Pulsa Q para salir.")
    print()

    sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)

    try:
        sock.connect((args.ip, args.port))

        # MODIFICACION IMPORTANTE:
        # Evita que Python se quede bloqueado infinito esperando respuesta.
        sock.settimeout(SOCKET_TIMEOUT_S)

    except OSError as e:
        print(f"No se pudo conectar con Unity: {e}")
        return

    print("Conectado con Unity por TCP.")
    print("Esperando imagenes...")
    print()

    move = ""
    last_time = time.perf_counter()
    measured_fps = 0.0
    timeout_counter = 0

    while True:
        loop_start = time.perf_counter()

        key = read_console_key()

        if key == "Q":
            print("Saliendo...")
            break

        if key in ["W", "A", "S", "D"]:
            move = key
        else:
            move = ""

        request = build_request(args.w, args.h, args.q, args.fps, move)

        try:
            # 1) Enviar peticion TCP a Unity
            sock.sendall(request)

            # 2) Leer cabecera de 4 bytes
            header = recv_exact(sock, RECV_HEADER_SIZE)

            # 3) Convertir esos 4 bytes a int unsigned big endian
            payload_size = struct.unpack("!I", header)[0]

            if payload_size <= 0:
                print("Respuesta vacia del servidor.")
                time.sleep(sleep_s)
                continue

            if payload_size > 20_000_000:
                print(f"Tamano de respuesta demasiado grande: {payload_size} bytes")
                break

            # 4) Leer exactamente el JPEG completo
            payload = recv_exact(sock, payload_size)

            timeout_counter = 0

        except socket.timeout:
            timeout_counter += 1

            print(
                f"Timeout {timeout_counter}: conectado, pero Unity no ha enviado respuesta "
                f"en {SOCKET_TIMEOUT_S} segundos."
            )
            print("Revisa en Unity que el servidor TCP haya recibido la peticion y capture imagen.")
            print("Si Unity esta pausado o con errores rojos, no respondera.")
            print()

            time.sleep(sleep_s)
            continue

        except ConnectionError as e:
            print(f"Conexion cerrada: {e}")
            break

        except OSError as e:
            print(f"Error TCP: {e}")
            break

        # 5) Si la respuesta no empieza como JPEG, probablemente es texto de error
        if not payload.startswith(b"\xff\xd8"):
            text_response = payload.decode("utf-8", errors="replace")
            print("Respuesta de Unity:")
            print(text_response)
            print()

            time.sleep(sleep_s)
            continue

        # 6) Decodificar JPEG
        img = decode_jpeg(payload)

        if img is None:
            print(f"No se pudo decodificar la imagen. bytes={len(payload)}")
            time.sleep(sleep_s)
            continue

        now = time.perf_counter()
        dt = now - last_time
        last_time = now

        if dt > 0:
            measured_fps = 1.0 / dt

        text = (
            f"TCP {img.shape[1]}x{img.shape[0]} "
            f"q={args.q} "
            f"bytes={len(payload)} "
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

        cv2.imshow("TCP JPEG Snapshot", img)

        cv2_key = cv2.waitKey(1) & 0xFF

        if cv2_key == ord("q") or cv2_key == 27:
            print("Saliendo...")
            break

        elapsed = time.perf_counter() - loop_start

        if elapsed < sleep_s:
            time.sleep(sleep_s - elapsed)

    sock.close()
    cv2.destroyAllWindows()


if __name__ == "__main__":
    main()