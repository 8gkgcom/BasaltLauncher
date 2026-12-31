"""Run Basalt's local API and shut it down when the desktop launcher closes."""
import _thread
import os
from pathlib import Path
import sys
import threading

package = Path(os.environ.get("BASALT_LAUNCHER_PACKAGE",
                              Path(__file__).resolve().parent / "basalt-v0.12.0-windows-x64")).resolve()
os.chdir(package)
sys.path.insert(0, str(package))
from serve.server import main


def watch_launcher():
    os.read(sys.stdin.fileno(), 1)
    _thread.interrupt_main()


if __name__ == "__main__":
    for variable, flag in (("BASALT_LAUNCHER_MODEL", "--alias"), ("BASALT_LAUNCHER_KEY", "--api-key")):
        value = os.environ.pop(variable, None)
        if value is not None:
            sys.argv.append(f"{flag}={value}")
    threading.Thread(target=watch_launcher, daemon=True).start()
    sys.exit(main())
