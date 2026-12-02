# Bloco (Tile) e ProtoLayout: nada disso pode ser removido nem renomeado (o Bloco chama por reflexão e o Wear OS lê por nome).
-keep class androidx.wear.protolayout.** { *; }
-keep class androidx.wear.tiles.** { *; }
-keep class com.google.protobuf.** { *; }
-keep class com.juliofreitas.controleventoinhas.relogio.PcTile { *; }
-dontwarn androidx.wear.protolayout.**
-dontwarn androidx.wear.tiles.**
-keep class com.juliofreitas.controleventoinhas.relogio.PcPowerTile { *; }
