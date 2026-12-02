"""Read fan tachometers already published to Windows. Never start a monitoring provider."""
import json
import math
import subprocess
import time


FRESH_SECONDS = 15
WMI_BOARD_FANS = r"""
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$rows = @()
foreach ($provider in 'LibreHardwareMonitor', 'OpenHardwareMonitor') {
    $rows = @(Get-CimInstance -Namespace "root/$provider" -ClassName Sensor -Filter "SensorType = 'Fan'" |
        Where-Object { $_.Parent -like '/lpc/*' -and $null -ne $_.Value } |
        ForEach-Object { @{id=$_.Identifier; name=$_.Name; rpm=$_.Value; detail=$provider} })
    if ($rows.Count) { break }
}
if (-not $rows.Count) {
    # DMTF CIM_Tachometer: SensorType 5 is a tachometer. Revolutions per minute
    # may be expressed as RPM directly or revolutions with the per-minute rate.
    $rows = @(Get-CimInstance -Namespace 'root/Hardware' -ClassName NumericSensor -Filter 'SensorType = 5' |
        Where-Object {
            $null -ne $_.CurrentReading -and
            (($_.BaseUnits -eq 19 -and $_.RateUnits -eq 0) -or ($_.BaseUnits -eq 38 -and $_.RateUnits -eq 4)) -and
            ($_.UnitModifier -ge -6 -and $_.UnitModifier -le 6)
        } |
        ForEach-Object { @{id=$_.DeviceID; name=$_.ElementName; detail='Windows tachometer'
            rpm=$_.CurrentReading * [Math]::Pow(10, $_.UnitModifier)} })
}
ConvertTo-Json -InputObject $rows -Compress
"""


def board_fans():
    """Current motherboard readings from an external provider, or an empty list."""
    try:
        result = subprocess.run(["powershell", "-NoProfile", "-NonInteractive", "-Command", WMI_BOARD_FANS],
                                capture_output=True, timeout=8, creationflags=0x08000000)
        rows = json.loads(result.stdout.decode("utf-8-sig"))
    except (OSError, ValueError, subprocess.SubprocessError):
        return []
    if not isinstance(rows, list):
        return []
    clean = {}
    for row in rows:
        if not isinstance(row, dict):
            continue
        key, name = row.get("id"), row.get("name")
        rpm = _reading(row.get("rpm"))
        if isinstance(key, str) and key and isinstance(name, str) and name.strip() and rpm is not None:
            sensor_id = f"board:{key}"
            clean[sensor_id] = {"id": sensor_id, "name": name, "rpm": rpm, "detail": row.get("detail", "")}
    return list(clean.values())


def _reading(v):
    if type(v) in (int, float) and 0 <= v <= 100000 and math.isfinite(v):
        return round(v)
    return None


def telemetry(worker, gpu, board):
    """One card per independent reading. An RGB device ID does not identify a tachometer."""
    cards = []

    def add(sensor_id, name, rpm=None, pct=None, *, detail="", pump=False):
        rpm, pct = _reading(rpm), _reading(pct)
        if rpm is not None or pct is not None:
            cards.append({"id": sensor_id, "name": name, "rpm": rpm, "pct": pct, "detail": detail, "pump": pump})

    now = time.monotonic()
    if worker and worker.is_alive():
        if worker.status_at is not None and now - worker.status_at <= FRESH_SECONDS:
            st = worker.status
            add("kraken:pump", "Kraken pump", st.get("pump_rpm"), st.get("pump_duty"), pump=True)
            add("kraken:radiator", "Kraken radiator fans", st.get("fan_rpm"), st.get("fan_duty"),
                detail="Radiator port")
        if worker.fan_status_at is not None and now - worker.fan_status_at <= FRESH_SECONDS:
            for i, port in enumerate(worker.fan_status, 1):
                mode = port.get("mode")
                if mode == "none":
                    continue
                add(f"nzxt:{i}", f"NZXT controller port {i}", port.get("rpm"), port.get("duty"),
                    detail=mode if mode in ("DC", "PWM") else "")
    cards.extend(board)
    if not gpu.get("error"):
        for i, pct in enumerate(gpu.get("fans") or [], 1):
            add(f"gpu:{i}", f"GPU fan {i}", pct=pct, detail="Speed percentage")
    return cards


def radiator_fan_count(path):
    """Read the locally confirmed radiator layout, which the USB header cannot enumerate."""
    try:
        with open(path, encoding="utf-8") as stream:
            layout = json.load(stream)
    except (OSError, ValueError):
        return 0
    count = layout.get("radiator_fans") if isinstance(layout, dict) else None
    return count if type(count) is int and 1 <= count <= 8 else 0


def cooling_components(readings, radiator_count, pny_4070_ti):
    """Show known physical fans alongside the available speed signals."""
    channels = [row["pct"] for row in readings if row["id"].startswith("gpu:")]
    components = []
    for row in readings:
        if row["id"] == "kraken:radiator" and radiator_count:
            components.extend({**row, "id": f"kraken:radiator:{i}", "name": f"Radiator fan {i}",
                               "detail": "Shared Kraken radiator header", "shared": True}
                              for i in range(1, radiator_count + 1))
        elif pny_4070_ti and row["id"].startswith("gpu:"):
            continue
        else:
            components.append(row)
    # PNY's RTX 4070 Ti variants have three fans. The driver exposes channel speeds,
    # without a mapping between those channels and individual fans.
    if pny_4070_ti:
        components.extend({"id": f"gpu:physical:{i}", "name": f"GPU fan {i}", "detail": "GPU controller channels",
                           "rpm": None, "pct": None, "channels": channels}
                          for i in range(1, 4))
    return components
