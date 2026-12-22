"""Query local AirPlay discovery on a selected IPv4 interface."""
import argparse
import socket
import struct
import time


def read_name(data, offset):
    labels, end, visited = [], None, set()
    while True:
        if offset in visited or offset >= len(data):
            raise ValueError("Invalid DNS name")
        visited.add(offset)
        size = data[offset]
        offset += 1
        if size == 0:
            return ".".join(labels), end or offset
        if size & 0xC0 == 0xC0:
            if offset >= len(data):
                raise ValueError("Invalid DNS pointer")
            end = end or offset + 1
            offset = ((size & 0x3F) << 8) | data[offset]
        else:
            if size > 63 or offset + size > len(data):
                raise ValueError("Invalid DNS label")
            labels.append(data[offset:offset + size].decode("utf-8", "replace"))
            offset += size


def records(data):
    _, _, questions, answers, authority, extra = struct.unpack_from("!6H", data)
    offset = 12
    for _ in range(questions):
        _, offset = read_name(data, offset)
        offset += 4
    for _ in range(answers + authority + extra):
        name, offset = read_name(data, offset)
        kind, _, _, size = struct.unpack_from("!HHIH", data, offset)
        offset += 10
        value = data[offset:offset + size]
        if len(value) != size:
            raise ValueError("Truncated DNS record")
        if kind == 1 and size == 4:
            detail = socket.inet_ntoa(value)
        elif kind == 12:
            detail, _ = read_name(data, offset)
        elif kind == 33 and size >= 7:
            target, _ = read_name(data, offset + 6)
            detail = f"{target}:{struct.unpack_from('!H', value, 4)[0]}"
        else:
            detail = ""
        yield name, kind, detail
        offset += size


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--interface", required=True)
    parser.add_argument("--name", default="_airplay._tcp.local")
    parser.add_argument("--multicast", action="store_true", help="Listen and query on mDNS port 5353")
    parser.add_argument("--listen-multicast", action="store_true", help="Listen on 5353 while querying from an ephemeral port")
    args = parser.parse_args()
    labels = args.name.rstrip(".").split(".")
    name = b"".join(bytes([len(label)]) + label.encode("ascii") for label in labels) + b"\0"
    query = struct.pack("!6H", 0, 0, 1, 0, 0, 0) + name + struct.pack("!HH", 12, 1 if args.multicast else 0x8001)
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
    if args.multicast or args.listen_multicast:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        sock.bind(("", 5353))
        sock.setsockopt(socket.IPPROTO_IP, socket.IP_ADD_MEMBERSHIP,
                        socket.inet_aton("224.0.0.251") + socket.inet_aton(args.interface))
    else:
        sock.bind((args.interface, 0))
    query_socket = sock
    if args.listen_multicast:
        query_socket = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
        query_socket.bind((args.interface, 0))
    query_socket.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_IF, socket.inet_aton(args.interface))
    sock.setsockopt(socket.IPPROTO_IP, socket.IP_MULTICAST_LOOP, 1)
    sock.settimeout(0.5)
    query_socket.sendto(query, ("224.0.0.251", 5353))
    deadline = time.monotonic() + 4
    count = 0
    while time.monotonic() < deadline:
        try:
            data, sender = sock.recvfrom(9000)
        except socket.timeout:
            continue
        if len(data) >= 12 and data[2] & 0x80:
            try:
                answers = list(records(data))
            except (ValueError, struct.error):
                continue
            if not any(args.name.lower() in name.lower() for name, _, _ in answers):
                continue
            count += 1
            print(f"Response from {sender[0]} ({len(data)} bytes)")
            for name, kind, detail in answers:
                if kind in (1, 12, 33):
                    print(f"  {kind}: {name} {detail}")
    sock.close()
    if query_socket != sock:
        query_socket.close()
    if not count:
        raise SystemExit("No mDNS response received on this interface")


if __name__ == "__main__":
    main()
