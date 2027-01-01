"""One command for a shell: python -X utf8 shell.py SHELLFOLDER [--photo FRONTPHOTO] [--photo-back BACKPHOTO]
Puts the recipe together and draws it from the front, the back and at an angle, beside the photo (compare.png)."""
from preview import *

if __name__ == "__main__": main(sys.argv[1:])
