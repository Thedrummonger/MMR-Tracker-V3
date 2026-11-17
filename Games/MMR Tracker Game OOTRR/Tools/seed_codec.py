"""Settings-string checksum used only to obtain upstream wire defaults."""
import base64


def murmur(data, seed=0):
    h = seed
    def rot(v, n):
        return ((v << n) | (v >> (32 - n))) & 0xffffffff
    for i in range(0, len(data) // 4 * 4, 4):
        k = int.from_bytes(data[i:i+4], 'little') * 0xcc9e2d51 & 0xffffffff
        k = rot(k, 15) * 0x1b873593 & 0xffffffff
        h = rot(h ^ k, 13)
        h = (h * 5 + 0xe6546b64) & 0xffffffff
    tail = data[len(data)//4*4:]
    if tail:
        k = int.from_bytes(tail, 'little') * 0xcc9e2d51 & 0xffffffff
        h ^= rot(k, 15) * 0x1b873593 & 0xffffffff
    h ^= len(data)
    h ^= h >> 16
    h = h * 0x85ebca6b & 0xffffffff
    h ^= h >> 13
    h = h * 0xc2b2ae35 & 0xffffffff
    return h ^ (h >> 16)


def encode_empty():
    h = murmur(b'', 0x4f4f5452)
    return 'OOTRR1-' + base64.b32encode(((h ^ (h >> 16)) & 0xffff).to_bytes(2, 'big')).decode().rstrip('=')
