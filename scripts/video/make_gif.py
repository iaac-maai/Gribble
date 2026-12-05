"""Makes the README's preview GIF from the frames render_video.py --frames wrote.

    .venv/Scripts/python scripts/video/make_gif.py <frames dir> media/video/breakpoint_preview.gif

Keeps the end of the heatmap orbit, the column flashing red, the collapse at real speed
and the start of the wreck orbit: about 10 s, looping.
"""

import glob
import os
import re
import sys

from PIL import Image

# Frames of the 3D part (render_video.py's timeline at 24 fps) and the step to keep.
PARTS = [(190, 288, 6),     # heatmap, last third of the orbit
         (300, 504, 6),     # demolition: the column flashes, the slab turns purple
         (505, 893, 6),     # collapse (rendered at half speed: every 6th = 3 simulation frames)
         (900, 1010, 9)]    # the wreck
DELAY = 90                  # ms per GIF frame


def main(src, out):
    files = {}
    for f in glob.glob(os.path.join(src, "f_*.png")):
        files[int(re.search(r"(\d+)\.png$", f).group(1))] = f
    picked = []
    for a, b, step in PARTS:
        for n in sorted(files):
            if a <= n <= b and (n - a) % step < 3:     # files are every 3rd frame
                picked.append(files[n])
    frames = [Image.open(f).convert("RGB") for f in picked]
    # One shared palette keeps the colours steady from frame to frame.
    palette = frames[len(frames) // 3].quantize(colors=128, method=Image.Quantize.MEDIANCUT)
    gif = [f.quantize(palette=palette, dither=Image.Dither.NONE) for f in frames]
    gif[0].save(out, save_all=True, append_images=gif[1:], duration=DELAY, loop=0, optimize=True)
    print("Wrote %s: %d frames, %.1f s, %.1f MB" % (out, len(gif), len(gif) * DELAY / 1000.0,
                                                     os.path.getsize(out) / 1e6))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
