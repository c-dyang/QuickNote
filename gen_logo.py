#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""QuickNote logo 生成器：Pillow 程序化绘制，输出 quicknote.ico + quicknote.png
设计：蓝紫圆角底 + 白色便签 + 三条浅蓝文字线 + 一条橙色高亮线（追加意象）"""

from PIL import Image, ImageDraw

S = 256
BG = (79, 109, 245, 255)        # #4F6DF5 蓝紫
BG_DARK = (63, 90, 214, 255)    # 底部加深
PAPER = (255, 255, 255, 255)
LINE = (199, 210, 254, 255)     # #C7D2FE 浅蓝
ACCENT = (245, 158, 11, 255)    # #F59E0B 橙


def rounded(draw, box, r, fill):
    draw.rounded_rectangle(box, radius=r, fill=fill)


def render(size):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    # 底：上下两截做微弱立体感
    rounded(d, (8, 8, S - 8, S - 8), 52, BG)
    d.rounded_rectangle((8, S // 2, S - 8, S - 8), radius=52, fill=BG_DARK)
    d.rectangle((8, S // 2, S - 8, S // 2 + 30), fill=BG)  # 接缝过渡
    # 便签纸
    rounded(d, (62, 52, 194, 204), 18, PAPER)
    # 文字线（三条浅蓝）
    d.rounded_rectangle((82, 88, 174, 100), radius=6, fill=LINE)
    d.rounded_rectangle((82, 118, 174, 130), radius=6, fill=LINE)
    d.rounded_rectangle((82, 148, 148, 160), radius=6, fill=LINE)
    # 高亮追加线（橙）
    d.rounded_rectangle((82, 178, 174, 190), radius=6, fill=ACCENT)
    return img.resize((size, size), Image.LANCZOS)


def main():
    sizes = [16, 24, 32, 48, 64, 128, 256]
    render(256).save("quicknote.ico", format="ICO",
                     sizes=[(s, s) for s in sizes])
    render(256).save("quicknote.png", format="PNG")
    print("logo OK: quicknote.ico / quicknote.png")


if __name__ == "__main__":
    main()
