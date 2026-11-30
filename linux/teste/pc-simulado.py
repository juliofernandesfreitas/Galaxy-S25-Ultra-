#!/usr/bin/env python3
"""
PC simulado para testar o serviço do Linux sem o hardware de verdade.

Monta uma pasta igual ao /sys do PC do Júlio (ROG STRIX B550-F GAMING WIFI II com Nuvoton NCT6798D,
Ryzen 7 5700X, XPG GAMMIX S70 Blade) e fica mexendo nos valores: a carga sobe e desce, as temperaturas
acompanham a carga e caem com as ventoinhas, e as RPM seguem o pwm (ou a curva da "BIOS" quando o
serviço devolve a ventoinha).

Uso:
    python3 pc-simulado.py PASTA            # cria e fica simulando (Ctrl+C para parar)
    python3 pc-simulado.py PASTA --uma-vez  # só cria
    python3 pc-simulado.py PASTA --nouveau  # a GTX 1050 Ti com o driver nouveau (sem o driver da NVIDIA)
Depois:
    CENTRALDOPC_SYSFS=PASTA CENTRALDOPC_RUN=PASTA/run XDG_CONFIG_HOME=PASTA/config centraldopc-servico
"""
import math
import os
import random
import struct
import sys
import time

ROOT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else "pc-simulado")


def w(path, value):
    full = os.path.join(ROOT, path)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    tmp = full + ".tmp"
    with open(tmp, "w") as f:
        f.write(str(value) + "\n")
    os.replace(tmp, full)


def r(path, default=None):
    try:
        with open(os.path.join(ROOT, path)) as f:
            return f.read().strip()
    except OSError:
        return default


def link(target_rel, link_rel):
    full = os.path.join(ROOT, link_rel)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    if os.path.islink(full) or os.path.exists(full):
        return
    os.symlink(os.path.relpath(os.path.join(ROOT, target_rel), os.path.dirname(full)), full)


# ---------------- Montagem ----------------

NCT = "devices/platform/nct6775.656/hwmon/hwmon2"
K10 = "devices/pci0000:00/0000:00:18.3/hwmon/hwmon1"
NVME_DEV = "devices/pci0000:00/0000:00:01.2/0000:01:00.0/nvme/nvme0"
NVME = NVME_DEV + "/hwmon0"
EC = "devices/platform/asus-ec-sensors/hwmon/hwmon3"
GPU_DEV = "devices/pci0000:00/0000:00:03.1/0000:07:00.0"
GPU = GPU_DEV + "/hwmon/hwmon4"
NOUVEAU = "--nouveau" in sys.argv

# Ventoinhas do NCT6798D: (número, nome no conector, RPM no máximo, ligada?)
FANS = [
    (1, "CPU_FAN", 2000, True),
    (2, "CHA_FAN1 (Delta)", 2900, True),
    (3, "CHA_FAN2 (topo)", 1650, True),
    (4, "CHA_FAN3 (frente)", 1650, True),
    (5, "CHA_FAN4", 0, False),
    (6, "AIO_PUMP", 0, False),
    (7, "W_PUMP+", 0, False),
]

NCT_TEMPS = [  # (n, rótulo)
    (1, "SYSTIN"), (2, "CPUTIN"), (3, "AUXTIN0"), (4, "AUXTIN1"), (5, "AUXTIN2"), (6, "AUXTIN3"), (7, "PECI Agent 0 Calibration"),
    (13, "TSI0_TEMP"),
]


def build():
    w("class/dmi/id/board_vendor", "ASUSTeK COMPUTER INC.")
    w("class/dmi/id/board_name", "ROG STRIX B550-F GAMING WIFI II")
    w("class/dmi/id/sys_vendor", "ASUS")

    w(NCT + "/name", "nct6798")
    link("devices/platform/nct6775.656", NCT + "/device")
    for n, label in NCT_TEMPS:
        w(f"{NCT}/temp{n}_label", label)
        w(f"{NCT}/temp{n}_input", 30000)
    for n, _, _, _ in FANS:
        w(f"{NCT}/fan{n}_input", 0)
        w(f"{NCT}/pwm{n}", 128)
        w(f"{NCT}/pwm{n}_enable", 5)   # Smart Fan IV (a BIOS controla)
    for i in range(7):
        w(f"{NCT}/in{i}_input", [1040, 1800, 3360, 3376, 1008, 1024, 3376][i])
    link(NCT, "class/hwmon/hwmon2")

    w(K10 + "/name", "k10temp")
    link("devices/pci0000:00/0000:00:18.3", K10 + "/device")
    w(K10 + "/temp1_label", "Tctl")
    w(K10 + "/temp3_label", "Tccd1")
    link(K10, "class/hwmon/hwmon1")

    w(NVME_DEV + "/model", "XPG GAMMIX S70 BLADE")
    w(NVME_DEV + "/serial", "2N0000000000")
    w(NVME + "/name", "nvme")
    link(NVME_DEV, NVME + "/device")
    w(NVME + "/temp1_label", "Composite")
    w(NVME + "/temp1_max", 84850)
    w(NVME + "/temp1_crit", 89850)
    w(NVME + "/temp2_label", "Sensor 1")
    w(NVME + "/temp3_label", "Sensor 2")
    link(NVME, "class/hwmon/hwmon0")

    w(EC + "/name", "asusec")
    for n, label in [(1, "Chipset"), (2, "CPU"), (3, "Motherboard"), (4, "T_Sensor"), (5, "VRM")]:
        w(f"{EC}/temp{n}_label", label)
        w(f"{EC}/temp{n}_input", -40000 if label == "T_Sensor" else 35000)
    link(EC, "class/hwmon/hwmon3")

    if NOUVEAU:
        # GTX 1050 Ti (GP107) no PCI, com o driver nouveau e o hwmon dele (temperatura e RPM, sem pwm)
        w(GPU_DEV + "/vendor", "0x10de")
        w(GPU_DEV + "/device", "0x1c82")
        w(GPU_DEV + "/class", "0x030000")
        os.makedirs(os.path.join(ROOT, "bus/pci/drivers/nouveau"), exist_ok=True)
        link("bus/pci/drivers/nouveau", GPU_DEV + "/driver")
        link(GPU_DEV, "bus/pci/devices/0000:07:00.0")
        w(GPU + "/name", "nouveau")
        link(GPU_DEV, GPU + "/device")
        w(GPU + "/temp1_input", 38000)
        w(GPU + "/fan1_input", 1100)
        link(GPU, "class/hwmon/hwmon4")

    cpuinfo = []
    for c in range(16):
        cpuinfo += [f"processor\t: {c}", "vendor_id\t: AuthenticAMD", "model name\t: AMD Ryzen 7 5700X 8-Core Processor", ""]
    w("proc/cpuinfo", "\n".join(cpuinfo))

    w("class/powercap/intel-rapl:0/name", "package-0")
    w("class/powercap/intel-rapl:0/energy_uj", 0)
    w("class/powercap/intel-rapl:0/max_energy_range_uj", 65532610987)
    for c in range(16):
        w(f"devices/system/cpu/cpu{c}/cpufreq/scaling_cur_freq", 3400000)

    # SMART do NVMe (512 bytes): 3% usado, 100% de reserva, 31 TB gravados
    smart = bytearray(512)
    smart[0] = 0
    struct.pack_into("<H", smart, 1, 273 + 40)
    smart[3], smart[4], smart[5] = 100, 10, 3
    struct.pack_into("<Q", smart, 32, int(38e12 / 512000))
    struct.pack_into("<Q", smart, 48, int(31e12 / 512000))
    os.makedirs(os.path.join(ROOT, "dev"), exist_ok=True)
    with open(os.path.join(ROOT, "dev", "nvme0.smart"), "wb") as f:
        f.write(smart)


# ---------------- Física de mentira ----------------

state = {
    "cpu": 45.0, "ccd": 43.0, "board": 33.0, "chipset": 48.0, "vrm": 40.0, "nvme": 41.0, "systin": 31.0,
    "rpm": {n: 0.0 for n, _, _, _ in FANS},
    "energy": 0.0,
}


def bios_pwm(temp):
    """Curva da 'BIOS' (Smart Fan IV): 30% até 40 °C, 100% em 75 °C."""
    return max(30, min(100, 30 + (temp - 40) * 2)) * 2.55


def step(t, dt):
    # Carga: mistura de "jogo" (alta) e "navegador" (baixa), trocando a cada ~2 minutos
    phase = (t / 120.0) % 2
    base = 0.75 if phase < 1 else 0.12
    load = max(0.02, min(1.0, base + 0.1 * math.sin(t / 7) + random.uniform(-0.05, 0.05)))
    watts = 18 + load * 58

    rpm = state["rpm"]
    for n, _, max_rpm, on in FANS:
        enable = int(r(f"{NCT}/pwm{n}_enable", "5") or 5)
        pwm = float(r(f"{NCT}/pwm{n}", "128") or 128)
        if enable != 1:
            pwm = bios_pwm(state["cpu"] if n == 1 else state["systin"] + 15)
            w(f"{NCT}/pwm{n}", int(pwm))
        target = 0.0
        if on:
            pct = pwm / 255
            target = 0 if pct < 0.12 else max_rpm * (0.18 + 0.82 * pct)
        rpm[n] += (target - rpm[n]) * min(1, dt * 1.6)
        w(f"{NCT}/fan{n}_input", int(max(0, rpm[n] + (random.uniform(-12, 12) if rpm[n] > 50 else 0))))

    cpu_fan = rpm[1] / 2000
    case_air = (rpm[2] / 2900 * 1.4 + rpm[3] / 1650 * 0.5 + rpm[4] / 1650 * 0.5) / 2.4
    amb = 26.0
    cpu_target = amb + 6 + watts * (0.62 - 0.30 * cpu_fan) + (1 - case_air) * 4
    state["cpu"] += (cpu_target - state["cpu"]) * min(1, dt / 6)
    state["ccd"] = state["cpu"] - 2.5
    state["systin"] += (amb + 5 + watts * 0.05 * (1.4 - case_air) - state["systin"]) * min(1, dt / 30)
    state["board"] = state["systin"] + 2
    state["chipset"] += (amb + 22 + load * 4 - case_air * 5 - state["chipset"]) * min(1, dt / 40)
    state["vrm"] += (amb + 8 + watts * 0.22 * (1.3 - case_air) - state["vrm"]) * min(1, dt / 20)
    state["nvme"] += (amb + 12 + load * 9 - case_air * 4 - state["nvme"]) * min(1, dt / 50)

    def mc(v):
        return int(round(v * 8)) * 125   # o NCT anda de 0,125 °C

    if NOUVEAU:
        w(f"{GPU}/temp1_input", int((state["systin"] + 12 + load * 25) * 1000))

    w(f"{K10}/temp1_input", mc(state["cpu"]))
    w(f"{K10}/temp3_input", mc(state["ccd"]))
    w(f"{NCT}/temp1_input", mc(state["systin"]))
    w(f"{NCT}/temp2_input", mc(state["cpu"] - 6))
    w(f"{NCT}/temp3_input", 93000)                      # AUXTIN0 solto: valor parado (o serviço esconde)
    w(f"{NCT}/temp4_input", mc(state["board"] + 1))
    w(f"{NCT}/temp5_input", 25000)                      # AUXTIN2 solto
    w(f"{NCT}/temp6_input", mc(state["vrm"] - 3))
    w(f"{NCT}/temp7_input", mc(state["cpu"]))
    w(f"{NCT}/temp13_input", mc(state["cpu"]))
    w(f"{EC}/temp1_input", mc(state["chipset"]))
    w(f"{EC}/temp2_input", mc(state["cpu"] - 1))
    w(f"{EC}/temp3_input", mc(state["board"]))
    w(f"{EC}/temp5_input", mc(state["vrm"]))
    w(f"{NVME}/temp1_input", mc(state["nvme"]))
    w(f"{NVME}/temp2_input", mc(state["nvme"] + 6))
    w(f"{NVME}/temp3_input", mc(state["nvme"] - 1))

    state["energy"] += watts * dt * 1e6
    w("class/powercap/intel-rapl:0/energy_uj", int(state["energy"]))
    for c in range(16):
        w(f"devices/system/cpu/cpu{c}/cpufreq/scaling_cur_freq", int(3400000 + load * 1150000 + random.uniform(-80000, 80000)))


def main():
    build()
    if "--uma-vez" in sys.argv:
        step(0, 0.5)
        return
    print(f"PC simulado em {ROOT} (Ctrl+C para parar)", flush=True)
    t0 = time.monotonic()
    last = t0
    while True:
        now = time.monotonic()
        step(now - t0, now - last)
        last = now
        time.sleep(0.5)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
