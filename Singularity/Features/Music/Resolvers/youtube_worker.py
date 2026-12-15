"""Resolve one YouTube video ID per line. Signed URLs stay on the private pipe."""
import re
import sys

def opus_packets():
    import av
    import ctypes
    import io
    import struct

    samples = ctypes.CDLL("libopus.so.0").opus_packet_get_nb_samples
    samples.argtypes = [ctypes.c_char_p, ctypes.c_int, ctypes.c_int]
    with av.open(io.BytesIO(sys.stdin.buffer.read()), format="webm") as container:
        stream = container.streams.audio[0]
        if stream.codec_context.name != "opus" or stream.codec_context.channels != 2:
            return
        frames = bytearray()
        for packet in container.demux(stream):
            if not packet.size:
                continue
            # WebM may trim the last timestamp even though the encoded frame is still 20 ms.
            payload = bytes(packet)
            if packet.size > 1275 or samples(payload, packet.size, 48000) != 960:
                return
            frames.extend(struct.pack("<H", packet.size))
            frames.extend(payload)
            if len(frames) > 8388608:
                return
        sys.stdout.buffer.write(frames)


if "--opus" in sys.argv:
    opus_packets()
    sys.exit()

import yt_dlp

options = dict(quiet=True, no_warnings=True, noplaylist=True, socket_timeout=5,
               retries=0, extractor_retries=0, format="bestaudio[protocol=https]")
with yt_dlp.YoutubeDL(options) as client:
    for line in sys.stdin:
        video = line.strip()
        url = ""
        try:
            if re.fullmatch(r"[a-zA-Z0-9_-]{11}", video):
                info = client.extract_info("https://www.youtube.com/watch?v=" + video, download=False)
                if not info.get("is_live"):
                    url = info["url"]
        except Exception:
            pass
        print(url, flush=True)
