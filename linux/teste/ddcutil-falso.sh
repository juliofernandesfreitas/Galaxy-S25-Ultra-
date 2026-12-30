#!/bin/sh
# ddcutil falso para o teste do monitor (3.30). O arquivo "caso" na pasta de estado escolhe a resposta:
#   ok (padrão) | semi2c | vazio | invalido
# Dois monitores: barramento 5 (LG, tudo: brilho, contraste, volume, entrada, energia) e 6 (Dell, só brilho, sem capacidades).
D="${CENTRALDOPC_DDC_STATE:-/tmp/ddc-falso}"; mkdir -p "$D"
c=$(cat "$D/caso" 2>/dev/null || echo ok)
echo "$@" >> "$D/chamadas"
bus=""
if [ "$1" = "--bus" ]; then bus="$2"; shift 2; fi
cmd="$1"; shift

val() { # barramento código padrão
  f="$D/b$1.$2"; if [ -f "$f" ]; then cat "$f"; else echo "$3"; fi
}
default() { # barramento código
  case "$1.$2" in
    5.10) echo 60;; 5.12) echo 50;; 5.62) echo 30;; 5.60) echo 15;; 5.d6) echo 1;; 5.dc) echo 5;; 5.e2) echo 1;;
    6.10) echo 40;; *) echo "";;
  esac
}

case "$c" in
semi2c) printf 'No /dev/i2c devices exist.\nddcutil requires module i2c-dev.\n' ; exit 1;;
esac

case "$cmd" in
detect)
  if [ "$c" = vazio ]; then echo "No displays found."; exit 0; fi
  cat <<EOT
Display 1
   I2C bus:             /dev/i2c-5
   DRM connector:       card1-DP-1
   EDID synopsis:
      Mfg id:           GSM - Goldstar Company Ltd
      Model:            LG ULTRAGEAR
      Product code:     23456  (0x5ba0)
      Serial number:    ABC123
      Binary serial number: 123456 (0x0001e240)
      Manufacture year: 2021,  Week: 17
   VCP version:         2.1

Display 2
   I2C bus:             /dev/i2c-6
   DRM connector:       card1-HDMI-A-1
   EDID synopsis:
      Mfg id:           DEL - Dell Inc.
      Model:            DELL P2214H
      Product code:     16568  (0x40b8)
      Serial number:    XYZ789
      Manufacture year: 2015,  Week: 3
   VCP version:         2.0
EOT
  if [ "$c" = invalido ]; then cat <<EOT

Invalid display
   I2C bus:             /dev/i2c-7
   EDID synopsis:
      Mfg id:           AOC - Philips
      Model:            Q27G2
   DDC communication failed
EOT
  fi;;
getvcp)
  fail=0
  if [ "$bus" = 5 ] && [ "$(val 5 d6 1)" = 4 ]; then echo "DDC communication failed" >&2; exit 1; fi   # monitor "desligado" não responde
  for code in "$@"; do
    cur=$(val "$bus" "$code" "$(default "$bus" "$code")")
    if [ -z "$cur" ]; then echo "VCP code 0x$code (Feature                       ): Unsupported feature code"; fail=1; continue; fi
    case "$code" in
      10) printf 'VCP code 0x10 (Brightness                    ): current value = %5d, max value = %5d\n' "$cur" 100;;
      12) printf 'VCP code 0x12 (Contrast                      ): current value = %5d, max value = %5d\n' "$cur" 100;;
      62) printf 'VCP code 0x62 (Audio speaker volume          ): current value = %5d, max value = %5d\n' "$cur" 100;;
      60) printf 'VCP code 0x60 (Input Source                  ): Input (sl=0x%02x)\n' "$cur";;
      dc) printf 'VCP code 0xdc (Display Application           ): Games (sl=0x%02x)\n' "$cur";;
      e2) printf 'VCP code 0xe2 (Manufacturer Specific         ): current value = %5d, max value = %5d\n' "$cur" 3;;
      d6) printf 'VCP code 0xd6 (Power mode                    ): DPM: On,  DPMS: Off (sl=0x%02x)\n' "$cur";;
    esac
  done
  exit $fail;;
setvcp)
  code="$1"; v="$2"
  [ -z "$(default "$bus" "$code")" ] && { echo "Setting value failed: feature not supported" >&2; exit 1; }
  echo "$v" > "$D/b$bus.$code";;
capabilities)
  if [ "$bus" = 6 ]; then echo "Unable to get capabilities for display" >&2; exit 1; fi
  cat <<EOT
Model: FAKE
MCCS version: 2.2
Commands:
   Command: 01 (VCP Request)
VCP Features:
   Feature: 10 (Brightness)
   Feature: 12 (Contrast)
   Feature: 62 (Audio speaker volume)
   Feature: 60 (Input Source)
      Values:
         0f: DisplayPort-1
         11: HDMI-1
   Feature: DC (Display Application)
      Values:
         00: Standard
         03: Movie
         05: Games
   Feature: E2 (Manufacturer Specific)
   Feature: D6 (Power mode)
      Values:
         01: DPM: On,  DPMS: Off
         04: DPM: Off, DPMS: On
EOT
  ;;
esac
