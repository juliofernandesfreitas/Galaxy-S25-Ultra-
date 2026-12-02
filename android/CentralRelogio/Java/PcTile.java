package com.juliofreitas.controleventoinhas.relogio;

import androidx.wear.protolayout.ActionBuilders;
import androidx.wear.protolayout.ColorBuilders;
import androidx.wear.protolayout.DimensionBuilders;
import androidx.wear.protolayout.LayoutElementBuilders;
import androidx.wear.protolayout.ModifiersBuilders;
import androidx.wear.protolayout.TimelineBuilders;
import androidx.wear.tiles.RequestBuilders;
import androidx.wear.tiles.TileBuilders;

/**
 * Desenho do Bloco (Tile) feito direto em Java, com a API original da ProtoLayout. A ligação C# dessa biblioteca
 * vem sem as medidas e devolvia objetos nulos no aparelho real (NullPointerException ao montar o bloco); aqui nada
 * passa por ela. Todo campo tem valor (nunca nulo) e o C# só entrega os textos e as cores já prontos.
 *
 * Campos de {@code a}, separados por \u001f:
 * 0 versão dos recursos, 1 pacote, 2 classe da tela principal, 3 nome do PC, 4 modo (0 sem pareamento, 1 sem leitura,
 * 2 online), 5 CPU, 6 GPU, 7 cor da CPU, 8 cor da GPU, 9 estado, 10 cor do estado, 11 aviso (pode ser vazio), 12 cor
 * do aviso, 13 botões (normal, timer, cancel), 14 cor de destaque, 15 cor do texto, 16 cor do texto apagado,
 * 17 cor de aviso, 18 cor de erro, 19 renovação em ms.
 */
public final class PcTile {
    private PcTile() {}

    private static final int CARD = 0xFF0B131D;

    public static TileBuilders.Tile build(String packed) {
        String[] a = packed.split("\u001f", -1);
        String res = a[0], pkg = a[1], cls = a[2], name = a[3];
        int mode = Integer.parseInt(a[4]);
        String cpu = a[5], gpu = a[6];
        int cpuC = Integer.parseInt(a[7]), gpuC = Integer.parseInt(a[8]);
        String status = a[9];
        int statusC = Integer.parseInt(a[10]);
        String line = a[11];
        int lineC = Integer.parseInt(a[12]);
        String buttons = a[13];
        int acc = Integer.parseInt(a[14]), text = Integer.parseInt(a[15]), sub = Integer.parseInt(a[16]);
        int warn = Integer.parseInt(a[17]), bad = Integer.parseInt(a[18]);
        long fresh = Long.parseLong(a[19]);

        LayoutElementBuilders.Column.Builder col = new LayoutElementBuilders.Column.Builder()
                .setHorizontalAlignment(LayoutElementBuilders.HORIZONTAL_ALIGN_CENTER);
        col.addContent(label(name, 12, sub, false));
        col.addContent(spacer(2, false));
        if (mode == 0) {
            col.addContent(label("Abra o app para conectar", 13, sub, false));
        } else {
            LayoutElementBuilders.Row.Builder row = new LayoutElementBuilders.Row.Builder()
                    .setVerticalAlignment(LayoutElementBuilders.VERTICAL_ALIGN_CENTER);
            row.addContent(metric(cpu, "CPU", mode == 2 ? text : sub, cpuC));
            row.addContent(spacer(24, true));
            row.addContent(metric(gpu, "GPU", mode == 2 ? text : sub, gpuC));
            col.addContent(row.build());
            col.addContent(spacer(2, false));
            col.addContent(label(status, 13, statusC, true));
        }
        if (line.length() > 0) col.addContent(label(line, 12, lineC, false));

        if (mode != 0) {
            col.addContent(spacer(6, false));
            LayoutElementBuilders.Row.Builder row = new LayoutElementBuilders.Row.Builder();
            if (buttons.equals("timer")) {
                row.addContent(chip("+15", "plus15", warn));
                row.addContent(spacer(6, true));
                row.addContent(chip("Cancelar", "cancel", bad));
            } else if (buttons.equals("cancel")) {
                row.addContent(chip("Cancelar", "cancel", bad));
            } else {
                row.addContent(chip("Perfil", "next", acc));
                row.addContent(spacer(6, true));
                row.addContent(chip("⏻ 30 min", "t30", warn));
            }
            col.addContent(row.build());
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
        return tile(res, root, fresh);
    }

    /** Desenho mínimo (só texto) para o caso de a montagem falhar: o bloco nunca abre preto. */
    public static TileBuilders.Tile simple(String res, String msg) {
        LayoutElementBuilders.Box root = new LayoutElementBuilders.Box.Builder()
                .setWidth(DimensionBuilders.expand())
                .setHeight(DimensionBuilders.expand())
                .addContent(label(msg, 12, 0xFFF8FAFC, false))
                .build();
        return tile(res, root, 60000L);
    }

    /** Qual botão do bloco foi tocado (vazio se nenhum ou se foi o fundo, que abre o app). */
    public static String lastClick(Object request) {
        try {
            RequestBuilders.TileRequest r = (RequestBuilders.TileRequest) request;
            String id = r.getCurrentState().getLastClickableId();
            return id == null || id.equals("open") ? "" : id;
        } catch (Throwable t) {
            return "";
        }
    }

    private static TileBuilders.Tile tile(String res, LayoutElementBuilders.LayoutElement root, long fresh) {
        return new TileBuilders.Tile.Builder()
                .setResourcesVersion(res)
                .setFreshnessIntervalMillis(fresh)
                .setTileTimeline(TimelineBuilders.Timeline.fromLayoutElement(root))
                .build();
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
                .setMaxLines(2)
                .setFontStyle(font)
                .build();
    }

    private static LayoutElementBuilders.LayoutElement spacer(float dp, boolean width) {
        LayoutElementBuilders.Spacer.Builder b = new LayoutElementBuilders.Spacer.Builder();
        if (width) b.setWidth(DimensionBuilders.dp(dp)); else b.setHeight(DimensionBuilders.dp(dp));
        return b.build();
    }

    private static LayoutElementBuilders.LayoutElement metric(String v, String name, int numColor, int nameColor) {
        LayoutElementBuilders.Column.Builder c = new LayoutElementBuilders.Column.Builder()
                .setHorizontalAlignment(LayoutElementBuilders.HORIZONTAL_ALIGN_CENTER);
        c.addContent(label(v, 30, numColor, true));
        c.addContent(label(name, 11, nameColor, false));
        return c.build();
    }

    private static LayoutElementBuilders.LayoutElement chip(String text, String id, int color) {
        ModifiersBuilders.Corner corner = new ModifiersBuilders.Corner.Builder()
                .setRadius(DimensionBuilders.dp(18)).build();
        ModifiersBuilders.Border border = new ModifiersBuilders.Border.Builder()
                .setColor(argb(color)).setWidth(DimensionBuilders.dp(1.5f)).build();
        ModifiersBuilders.Padding pad = new ModifiersBuilders.Padding.Builder()
                .setStart(DimensionBuilders.dp(12)).setEnd(DimensionBuilders.dp(12))
                .setTop(DimensionBuilders.dp(7)).setBottom(DimensionBuilders.dp(7)).build();
        return new LayoutElementBuilders.Box.Builder()
                .setModifiers(new ModifiersBuilders.Modifiers.Builder()
                        .setClickable(new ModifiersBuilders.Clickable.Builder().setId(id)
                                .setOnClick(new ActionBuilders.LoadAction.Builder().build()).build())
                        .setBackground(new ModifiersBuilders.Background.Builder()
                                .setColor(argb(CARD)).setCorner(corner).build())
                        .setBorder(border)
                        .setPadding(pad)
                        .build())
                .addContent(label(text, 13, color, true))
                .build();
    }
}
