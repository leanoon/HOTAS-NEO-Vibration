"""Read the Thrustmaster SDK's device list or try a bounded NEO vibration test."""

import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import struct
import time


def configured_bridge():
    settings = Path(__file__).with_name("settings.json")
    try:
        data = json.loads(settings.read_text(encoding="utf-8-sig"))
        return Path(data["thrustmasterBridgeDllPath"])
    except (OSError, ValueError, KeyError, TypeError):
        return None


DEFAULT_BRIDGE = configured_bridge()
DEVICE_INFO_SIZE = 0x648
DEVICE_PATH_OFFSET = 0x210
NEO_IDS = struct.pack("<HH", 0x044F, 0x2800)
RUMBLE_CAPABILITIES = 0x628
RUMBLE_PROPERTY = 0x03003000
KNOWN_BRIDGE = "5c97f8ffb504263894e17f00dc32a5659cb4117dbfdf2803df6778079d5637aa"
SEARCH_SYSTEM32 = 0x800
# These two verified 2.71 builds store the rumble values then return -2 from
# that SDK branch. Other SDK builds have not been verified for this behavior.
KNOWN_RUMBLE_LIBRARIES = {
    "c762925ef08a37826c8bdd7c5cb422468895bd015917e475eb5c4642ec51c551",
    "c895c08d484642dec1ce63f80c71f079afcd83b8cc779b83d2cdf5a82ffa3ed7",
}


def bind(library, name, *parameters):
    function = getattr(library, name)
    function.argtypes = parameters
    function.restype = ctypes.c_int
    return function


def find_neo_via_hid():
    try:
        import hid
    except ImportError:
        print("Optional HID enumeration is unavailable (Python hid module is missing).")
        return

    devices = hid.enumerate(0x044F, 0x2800)
    print(f"Standard HID enumeration: {len(devices)} NEO interface(s)")
    for device in devices:
        print(
            f"  {device.get('product_string') or '(no product name)'}; "
            f"usage {device.get('usage_page', 0):04x}:{device.get('usage', 0):04x}"
        )


def set_rumble(set_properties, handle, percent):
    value = round(percent * 65535 / 100)
    motors = ctypes.create_string_buffer(struct.pack("<I4H", 12, value, value, value, value))
    args = ctypes.create_string_buffer(56)
    struct.pack_into("<II", args, 0, 56, 0x10)
    struct.pack_into("<QI", args, 44, ctypes.addressof(motors), 12)
    return set_properties(handle, RUMBLE_PROPERTY, args)


def test_rumble(set_properties, handle, verified_library):
    accepted_results = {0, -2} if verified_library else {0}
    print("Trying two brief pulses on the NEO only.", flush=True)
    try:
        for percent, seconds in ((25, 0.25), (45, 0.35)):
            result = set_rumble(set_properties, handle, percent)
            print(f"  Set vibration to {percent}%: SDK result {result}", flush=True)
            if result not in accepted_results:
                return False
            time.sleep(seconds)
            stopped = set_rumble(set_properties, handle, 0)
            print(f"  Stop: SDK result {stopped}", flush=True)
            if stopped not in accepted_results:
                return False
            time.sleep(0.7)
        print("Sequence dispatched. Physical vibration requires observation on the joystick.")
        return True
    finally:
        set_rumble(set_properties, handle, 0)


def read_sdk_devices(bridge_path, specific_features, open_neo, pulse):
    with os.add_dll_directory(str(bridge_path.parent)):
        native_path = bridge_path.parent / "tm_api_lib_x64.dll"
        verified_library = hashlib.sha256(native_path.read_bytes()).hexdigest() in KNOWN_RUMBLE_LIBRARIES
        if not verified_library or hashlib.sha256(bridge_path.read_bytes()).hexdigest() != KNOWN_BRIDGE:
            raise SystemExit("Unverified Thrustmaster SDK library, diagnostic stopped.")
        native_library = ctypes.WinDLL(str(native_path), winmode=SEARCH_SYSTEM32)
        bridge = ctypes.WinDLL(str(bridge_path), winmode=SEARCH_SYSTEM32)
        init = bind(bridge, "tm_api_init", ctypes.c_uint32, ctypes.c_void_p)
        update = bind(bridge, "tm_api_update", ctypes.c_uint32, ctypes.POINTER(ctypes.c_uint32))
        get_count = bind(bridge, "tm_api_get_device_count", ctypes.POINTER(ctypes.c_uint32))
        get_info = bind(bridge, "tm_api_get_device_info", ctypes.c_uint32, ctypes.c_void_p)
        open_device = bind(bridge, "tm_api_open_device", ctypes.c_uint32, ctypes.POINTER(ctypes.c_uint32))
        close_device = bind(bridge, "tm_api_close_device", ctypes.c_uint32)
        set_properties = bind(bridge, "tm_api_set_properties", ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p)
        exit_sdk = bind(bridge, "tm_api_exit")

        result = init(0x800 if specific_features else 0, None)
        print(f"Thrustmaster SDK initialize: {result}", flush=True)
        if result != 0:
            return False

        try:
            last_state = None
            deadline = time.monotonic() + 8
            while time.monotonic() < deadline:
                event = ctypes.c_uint32()
                count = ctypes.c_uint32()
                updated = update(0, ctypes.byref(event))
                counted = get_count(ctypes.byref(count))
                state = updated, event.value, counted, count.value
                if state != last_state:
                    print(f"SDK update/event/count result/devices: {state}", flush=True)
                    last_state = state
                if counted == 0 and count.value > 0:
                    break
                time.sleep(0.05)

            neo_seen = False
            for index in range(count.value if counted == 0 else 0):
                info = ctypes.create_string_buffer(DEVICE_INFO_SIZE)
                struct.pack_into("<I", info, 0, DEVICE_INFO_SIZE)
                status = get_info(index, info)
                if status != 0:
                    print(f"  Device {index}: SDK error {status}")
                    continue
                path = info.raw[DEVICE_PATH_OFFSET : DEVICE_PATH_OFFSET + 520]
                path = path.decode("utf-16-le", errors="replace").split("\0", 1)[0]
                has_neo_ids = NEO_IDS in info.raw[:DEVICE_PATH_OFFSET] and "vid_044f&pid_2800" in path.casefold()
                if not has_neo_ids:
                    continue

                neo_seen = True
                capability = info.raw[RUMBLE_CAPABILITIES]
                print(f"  NEO #{index}: SDK vibration capability flag 0x{capability:02x}")
                if open_neo:
                    handle = ctypes.c_uint32()
                    opening = open_device(index, ctypes.byref(handle))
                    print(f"  Open NEO: {opening}, handle assigned: {bool(handle.value)}")
                    if opening == 0 and handle.value:
                        try:
                            info_status = get_info(handle.value, info)
                            print(f"  Get capabilities on open device: {info_status}")
                            if pulse:
                                device_path = info.raw[DEVICE_PATH_OFFSET:].decode("utf-16-le", errors="ignore")
                                if (info_status != 0 or not info.raw[RUMBLE_CAPABILITIES] & 0xF0
                                        or "vid_044f&pid_2800" not in device_path.casefold()):
                                    print("  The open handle did not verify as a vibration-capable NEO.")
                                    return False
                                return test_rumble(set_properties, handle.value, verified_library)
                        finally:
                            print(f"  Close NEO: {close_device(handle.value)}")
                    if pulse:
                        return False
            return neo_seen
        finally:
            exit_sdk()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bridge", type=Path, default=DEFAULT_BRIDGE)
    parser.add_argument("--all-features", action="store_true")
    parser.add_argument("--open", action="store_true", help="also try a temporary NEO handle without issuing effects")
    parser.add_argument("--pulse", action="store_true", help="send two short vibration pulses, then stop and release")
    args = parser.parse_args()
    if args.bridge is None:
        parser.error("Set thrustmasterBridgeDllPath in settings.json or supply --bridge.")

    find_neo_via_hid()
    if not read_sdk_devices(args.bridge.resolve(strict=True), not args.all_features, args.open or args.pulse, args.pulse):
        raise SystemExit("NEO enumeration or vibration test did not complete successfully.")


if __name__ == "__main__":
    main()
