"""Check the local LMU SDK against ApexTrace's x64 reader. Requires libclang."""

import argparse
import hashlib
import sys
import tempfile
from pathlib import Path

try:
    from clang import cindex
except ModuleNotFoundError:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "artifacts" / "abi" / "deps"))
    from clang import cindex


# Structure size, alignment and fields grouped by canonical C++ type.
# Offsets are bytes from the start of each structure. Keep independent of C#.
LAYOUT = {
    "TelemVect3": (24, 4, {}),
    "TelemWheelV01": (260, 4, {
        "double": {
            "mSuspensionDeflection": 0, "mRideHeight": 8, "mSuspForce": 16,
            "mBrakeTemp": 24, "mBrakePressure": 32, "mRotation": 40, "mLateralPatchVel": 48,
            "mLongitudinalPatchVel": 56, "mCamber": 80, "mTireLoad": 104,
            "mGripFract": 112, "mPressure": 120, "mWear": 152, "mToe": 196,
            "mTireCarcassTemperature": 204,
        },
        "double[3]": {"mTemperature": 128},
        "unsigned char": {"mSurfaceType": 176},
        "bool": {"mFlat": 177, "mDetached": 178},
    }),
    "TelemInfoV01": (1888, 4, {
        "long": {"mID": 0, "mLapNumber": 20, "mGear": 352, "mCurrentSector": 600},
        "double": {
            "mElapsedTime": 12, "mLapStartET": 24, "mEngineRPM": 356, "mUnfilteredThrottle": 388,
            "mUnfilteredBrake": 396, "mUnfilteredSteering": 404, "mUnfilteredClutch": 412,
            "mFuel": 524, "mRearBrakeBias": 664, "mBatteryChargeFraction": 704,
        },
        "char[64]": {"mVehicleName": 32, "mTrackName": 96},
        "TelemVect3": {"mPos": 160, "mLocalVel": 184, "mLocalAccel": 208, "mLocalRot": 304},
        "TelemVect3[3]": {"mOri": 232},
        "char[18]": {"mFrontTireCompoundName": 620, "mRearTireCompoundName": 638},
        "float": {"mPhysicalSteeringWheelRange": 692},
        "unsigned char": {
            "mElectricBoostMotorState": 744, "mTC": 750, "mTCSlip": 752, "mTCCut": 754,
            "mABS": 756, "mMotorMap": 758, "mMigration": 760, "mFrontAntiSway": 762, "mRearAntiSway": 764,
        },
        "bool": {"mLapInvalidated": 745, "mABSActive": 746, "mTCActive": 747},
        "char[30]": {"mVehicleModel": 796},
        "TelemWheelV01[4]": {"mWheel": 848},
    }),
    "VehicleScoringInfoV01": (584, 4, {
        "long": {"mID": 0},
        "double": {
            "mLapDist": 104, "mPathLateral": 112, "mTrackEdge": 120, "mLastSector1": 152,
            "mLastSector2": 160, "mLastLapTime": 168, "mLapStartET": 256,
        },
        "signed char": {"mSector": 102, "mControl": 197},
        "bool": {"mIsPlayer": 196, "mInPits": 198},
        "char[32]": {"mVehicleClass": 200},
        "TelemVect3": {"mPos": 264},
        "unsigned char": {"mCountLapFlag": 506},
    }),
    "ScoringInfoV01": (548, 4, {
        "long": {"mSession": 64, "mNumVehicles": 104},
        "double": {
            "mCurrentET": 68, "mLapDist": 88, "mDarkCloud": 212, "mRaining": 220,
            "mAmbientTemp": 228, "mTrackTemp": 236, "mMinPathWetness": 268,
        },
        "bool": {"mInRealtime": 115},
        "TelemVect3": {"mWind": 244},
        "unsigned char": {"mTrackGripLevel": 349},
    }),
    "ApplicationStateV01": (260, 4, {}),
    "SharedMemoryGeneric": (332, 4, {"SharedMemoryEvent[16]": {"events": 0}}),
    "SharedMemoryPathData": (1300, 1, {}),
    "SharedMemoryScoringData": (126832, 8, {
        "ScoringInfoV01": {"scoringInfo": 0},
        "unsigned long long": {"scoringStreamSize": 552},
        "VehicleScoringInfoV01[104]": {"vehScoringInfo": 560},
    }),
    "SharedMemoryTelemetryData": (196356, 4, {
        "unsigned char": {"activeVehicles": 0, "playerVehicleIdx": 1},
        "bool": {"playerHasVehicle": 2},
        "TelemInfoV01[104]": {"telemInfo": 4},
    }),
    "SharedMemoryObjectOut": (324824, 8, {
        "SharedMemoryGeneric": {"generic": 0}, "SharedMemoryPathData": {"paths": 332},
        "SharedMemoryScoringData": {"scoring": 1632}, "SharedMemoryTelemetryData": {"telemetry": 128464},
    }),
    "SharedMemoryLayout": (324824, 8, {"SharedMemoryObjectOut": {"data": 0}}),
}


def parse(headers):
    # Only declarations are required. Supply x64 Windows SDK aliases on hosts
    # without Visual Studio and skip all SDK implementations. Never copy the SDK.
    with tempfile.TemporaryDirectory() as work:
        temp = Path(work)
        (temp / "windows.h").write_text(
            "using HWND = void*; using HANDLE = void*; using LONG = long; using DWORD = unsigned long;\n"
            "#define MAX_PATH 260\n#define NULL 0\n#define INFINITE 0xffffffff\n")
        (temp / "optional").write_text("namespace std { template<typename T> class optional; }")
        (temp / "cmath").write_text("using float_t = float;")
        source = temp / "verify.cpp"
        source.write_text('using uint8_t = unsigned char; using uint32_t = unsigned int;\n'
                          '#include "SharedMemoryInterface.hpp"\n')
        unit = cindex.Index.create().parse(
            str(source),
            args=["-target", "x86_64-pc-windows-msvc", "-std=c++20", "-nostdinc", f"-I{temp}", f"-I{headers}"],
            options=cindex.TranslationUnit.PARSE_SKIP_FUNCTION_BODIES)
        if len(unit.diagnostics):
            raise SystemExit("\n".join(str(d) for d in unit.diagnostics))
        return unit


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("headers", nargs="?", type=Path, default=Path(
        r"D:\SteamLibrary\steamapps\common\Le Mans Ultimate\Support\SharedMemoryInterface"))
    headers = parser.parse_args().headers.resolve(strict=True)
    for name in ["SharedMemoryInterface.hpp", "InternalsPlugin.hpp", "PluginObjects.hpp"]:
        print(name, hashlib.sha256((headers / name).read_bytes()).hexdigest().upper())
    unit = parse(headers)
    records = {c.spelling: c for c in unit.cursor.get_children() if c.is_definition()}
    errors = []
    checks = 0

    def check(label, actual, expected):
        nonlocal checks
        checks += 1
        if actual != expected:
            errors.append(f"{label} expected {expected}, found {actual}")

    for name, (size, alignment, groups) in LAYOUT.items():
        record = records.get(name)
        if not record:
            errors.append(f"Missing type {name}")
            continue
        check(name, (record.type.get_size(), record.type.get_align()), (size, alignment))
        fields = {f.spelling: (f.type.get_canonical().spelling, f.get_field_offsetof() / 8)
                  for f in record.get_children() if f.kind == cindex.CursorKind.FIELD_DECL}
        for kind, offsets in groups.items():
            for field, offset in offsets.items():
                check(f"{name}.{field}", fields.get(field), (kind, offset))
    for i, axis in enumerate("xyz"):
        check(f"TelemVect3.{axis}", records["TelemVect3"].type.get_offset(axis), i * 64)
    if errors:
        raise SystemExit("\n".join(errors))
    print(f"Verified {checks} layout checks across {len(LAYOUT)} types. Review semantics before pinning a new SDK.")


if __name__ == "__main__":
    main()
