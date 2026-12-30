"""Prints pictures small and as text, so the log of a test run is all that's needed to see them."""
import base64, io, sys
from PIL import Image

for path in sys.argv[1:]:
    if "*" in path:
        continue
    picture = Image.open(path).convert("RGB")
    picture.thumbnail((1000, 900))
    out = io.BytesIO()
    picture.save(out, "JPEG", quality=60)
    print("SHOT", path.replace("\\", "/").split("/")[-1], base64.b64encode(out.getvalue()).decode())
