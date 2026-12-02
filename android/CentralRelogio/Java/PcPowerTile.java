package com.juliofreitas.controleventoinhas.relogio;

import androidx.wear.protolayout.ActionBuilders;
import androidx.wear.protolayout.ColorBuilders;
import androidx.wear.protolayout.DimensionBuilders;
import androidx.wear.protolayout.LayoutElementBuilders;
import androidx.wear.protolayout.ModifiersBuilders;
import androidx.wear.protolayout.TimelineBuilders;
import androidx.wear.tiles.TileBuilders;

/**
 * Segundo Bloco (Tile): "Ventoinhas e energia". Perfil de ventoinhas com anterior e próximo, Suspender, Ligar (Wake-on-LAN) e
 * Reiniciar no outro sistema (só se o PC tem a função). Os três botões de energia pedem um segundo toque em 3 s: o botão
 * armado vira "Confirmar". Feito em Java com a API original da ProtoLayout (a ligação C# devolvia nulos), como o PcTile.
 *
 * Campos de {@code a}, separados por \u001f:
 * 0 versão dos recursos, 1 pacote, 2 classe da tela principal, 3 nome do PC e sistema, 4 modo (0 sem pareamento, 1 sem leitura,
 * 2 online), 5 perfil, 6 cor do perfil, 7 botão armado (vazio, sleep, wake ou bootswitch), 8 texto do botão de reiniciar no outro
 * sistema (vazio = esconde), 9 aviso (pode ser vazio), 10 cor do aviso, 11 destaque, 12 texto, 13 texto apagado, 14 aviso,
 * 15 erro, 16 renovação em ms.
 */
public final class PcPowerTile {
    private PcPowerTile() {}

    private static final int CARD = 0xFF0B131D;

    public static TileBuilders.Tile build(String packed) {
        String[] a = packed.split("\u001f", -1);
        String res = a[0], pkg = a[1], cls = a[2], name = a[3];
        int mode = Integer.parseInt(a[4]);
        String profile = a[5];
        int profileC = Integer.parseInt(a[6]);
        String armed = a[7], boot = a[8], line = a[9];
        int lineC = Integer.parseInt(a[10]);
        int acc = Integer.parseInt(a[11]), text = Integer.parseInt(a[12]), sub = Integer.parseInt(a[13]);
        int warn = Integer.parseInt(a[14]), bad = Integer.parseInt(a[15]);
        long fresh = Long.parseLong(a[16]);

        LayoutElementBuilders.Column.Builder col = new LayoutElementBuilders.Column.Builder()
                .setHorizontalAlignment(LayoutElementBuilders.HORIZONTAL_ALIGN_CENTER);
        col.addContent(label(name, 12, sub, false));
        if (mode == 0) {
            col.addContent(label("Abra o app para conectar", 13, sub, false));
        } else {
            col.addContent(spacer(3, false));
            LayoutElementBuilders.Row.Builder prof = new LayoutElementBuilders.Row.Builder()
                    .setVerticalAlignment(LayoutElementBuilders.VERTICAL_ALIGN_CENTER);
            prof.addContent(chip("‹", "prof_prev", acc, false, 13));
            prof.addContent(spacer(6, true));
            prof.addContent(label(profile, 15, profileC, true));
            prof.addContent(spacer(6, true));
            prof.addContent(chip("›", "prof_next", acc, false, 13));
            col.addContent(prof.build());
            col.addContent(spacer(5, false));
            LayoutElementBuilders.Row.Builder power = new LayoutElementBuilders.Row.Builder();
            power.addContent(power("Suspender", "sleep", armed, warn, text));
            power.addContent(spacer(6, true));
            power.addContent(power("Ligar", "wake", armed, acc, text));
            col.addContent(power.build());
            if (boot.length() > 0) {
                col.addContent(spacer(5, false));
                col.addContent(power(boot, "bootswitch", armed, bad, text));
            }
            if (line.length() > 0) {
                col.addContent(spacer(3, false));
                col.addContent(label(line, 11, lineC, false));
            }
        }

        ActionBuilders.LaunchAction open = new ActionBuilders.LaunchAction.Builder()
                .setAndroidActivity(new ActionBuilders.AndroidActivity.Builder()
                        .setPackageName(pkg).setClassName(cls).build())
                .build();
        LayoutElementBuilders.Box root = new LayoutElementBuilders.Box.Builder()
                .setWidth(DimensionBuilders.expand())
                .setHeight(DimensionBuilders.expand())
                .setHorizontalAlignment(LayoutElementBuilders.HORIZONTAL_ALIGN_CENTER)
                .setVerticalAlignment(LayoutElementBuilders.VERTICAL_ALIGN_CENTER)
                .setModifiers(new ModifiersBuilders.Modifiers.Builder()
                        .setClickable(new ModifiersBuilders.Clickable.Builder().setId("open").setOnClick(open).build())
                        .build())
                .addContent(col.build())
                .build();
        return new TileBuilders.Tile.Builder()
                .setResourcesVersion(res)
                .setFreshnessIntervalMillis(fresh)
                .setTileTimeline(TimelineBuilders.Timeline.fromLayoutElement(root))
                .build();
    }

    /** Botão de energia: normal com a cor do perfil dele; armado vira cheio, "Confirmar". */
    private static LayoutElementBuilders.LayoutElement power(String text, String id, String armed, int color, int fg) {
        boolean on = id.equals(armed);
        return chip(on ? "Confirmar" : text, id, color, on, 12);
    }

    private static ColorBuilders.ColorProp argb(int c) { return ColorBuilders.argb(c); }

    private static LayoutElementBuilders.LayoutElement label(String t, float sp, int color, boolean bold) {
        LayoutElementBuilders.FontStyle font = new LayoutElementBuilders.FontStyle.Builder()
                .setColor(argb(color))
                .setWeight(bold ? LayoutElementBuilders.FONT_WEIGHT_BOLD : LayoutElementBuilders.FONT_WEIGHT_NORMAL)
                .setSize(DimensionBuilders.sp(sp))
                .build();
        return new LayoutElementBuilders.Text.Builder()
                .setText(t == null ? "" : t)
                .setMaxLines(1)
                .setFontStyle(font)
                .build();
    }

    private static LayoutElementBuilders.LayoutElement spacer(float dp, boolean width) {
        LayoutElementBuilders.Spacer.Builder b = new LayoutElementBuilders.Spacer.Builder();
        if (width) b.setWidth(DimensionBuilders.dp(dp)); else b.setHeight(DimensionBuilders.dp(dp));
        return b.build();
    }

    private static LayoutElementBuilders.LayoutElement chip(String text, String id, int color, boolean filled, float sp) {
        ModifiersBuilders.Corner corner = new ModifiersBuilders.Corner.Builder()
                .setRadius(DimensionBuilders.dp(16)).build();
        ModifiersBuilders.Border border = new ModifiersBuilders.Border.Builder()
                .setColor(argb(color)).setWidth(DimensionBuilders.dp(1.5f)).build();
        ModifiersBuilders.Padding pad = new ModifiersBuilders.Padding.Builder()
                .setStart(DimensionBuilders.dp(10)).setEnd(DimensionBuilders.dp(10))
                .setTop(DimensionBuilders.dp(5)).setBottom(DimensionBuilders.dp(5)).build();
        return new LayoutElementBuilders.Box.Builder()
                .setModifiers(new ModifiersBuilders.Modifiers.Builder()
                        .setClickable(new ModifiersBuilders.Clickable.Builder().setId(id)
                                .setOnClick(new ActionBuilders.LoadAction.Builder().build()).build())
                        .setBackground(new ModifiersBuilders.Background.Builder()
                                .setColor(argb(filled ? color : CARD)).setCorner(corner).build())
                        .setBorder(border)
                        .setPadding(pad)
                        .build())
                .addContent(label(text, sp, filled ? 0xFF000000 : color, true))
                .build();
    }
}
