#!/bin/sh
# efibootmgr falso para testar "Reiniciar no outro sistema" sem mexer no firmware.
# Uso: CENTRALDOPC_EFIBOOTMGR=este-arquivo CENTRALDOPC_EFI_STATE=pasta  (o serviço e o teste usam a mesma pasta)
# O arquivo "bootnext" guarda o --bootnext; se existir o arquivo "dupla", aparece um segundo Windows com nome parecido mas diferente (para testar a entrada ambígua).
S="${CENTRALDOPC_EFI_STATE:-/tmp/efi-falso}"
mkdir -p "$S"
if [ "$1" = "--bootnext" ]; then echo "$2" > "$S/bootnext"; exit 0; fi
echo "BootCurrent: 0003"
echo "Timeout: 1 seconds"
[ -f "$S/bootnext" ] && echo "BootNext: $(cat "$S/bootnext")"
echo "BootOrder: 0003,0001,0000"
printf 'Boot0000* UEFI: PXE IPv4\tPciRoot(0x0)/Pci(0x1,0x0)\n'
W1="Windows Boot Manager"; [ -f "$S/dupla" ] && W1="Windows Boot Manager A"
printf 'Boot0001* %s\tHD(1,GPT,aaaa)/File(\\EFI\\Microsoft\\Boot\\bootmgfw.efi)\n' "$W1"
printf 'Boot0003* debian\tHD(1,GPT,aaaa)/File(\\EFI\\debian\\shimx64.efi)\n'
[ -f "$S/dupla" ] && printf 'Boot0004* Windows Boot Manager B\tHD(2,GPT,bbbb)/File(\\EFI\\Microsoft\\Boot\\bootmgfw.efi)\n'
exit 0
