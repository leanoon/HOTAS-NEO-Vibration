"""Run a HOTAS NEO diagnostic with the built vibration program."""

import argparse
from pathlib import Path
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--open", action="store_true", help="verify that the device opens without playing a pulse")
    parser.add_argument("--pulse", action="store_true", help="send two short vibration pulses, then stop")
    parser.add_argument("--all-features", action="store_true", help="enable the SDK's standard input features")
    parser.add_argument("--bridge", type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()

    root = Path(__file__).resolve().parent
    program = root / "publish-tray-v2" / "NeoHaptics.dll"
    if not program.is_file():
        parser.error("Run Build-NEO.cmd first.")

    config = root / "settings.json"
    if not config.is_file():
        config = root / "settings.example.json"
    command = [
        "dotnet", str(program),
        "--device-test" if args.pulse else "--probe-device",
        "--config", str(config),
    ]
    if args.open:
        command.append("--open")
    if args.all_features:
        command.append("--all-features")

    try:
        return subprocess.run(command, check=False).returncode
    except FileNotFoundError:
        parser.error("The .NET command was not found.")


if __name__ == "__main__":
    raise SystemExit(main())
