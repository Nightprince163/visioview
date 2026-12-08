"""
生成 VisioView 图标（方案 B：扁平现代 + 流程）。

设计：Visio 2024 官方深蓝渐变圆角正方形（边长=图标一半）+ 白色 V；
右侧三条亮蓝圆角长条纵向排列、左端压在方块下层，两个深蓝实心三角
箭头自上而下连接表示流程。方块与箭头带柔和投影，增加层次。

小尺寸会主动简化（渐变收成纯色、去掉投影和递进色），只保留结构性
识别——16px 下那些细节本来就看不见，留着只会让图标发糊。

用法：python assets/make_icon.py
产出：VisioView.svg / VisioView.ico / VisioView-256.png
"""
import io
import os
import struct
from PIL import Image, ImageDraw, ImageFilter, ImageChops

HERE = os.path.dirname(os.path.abspath(__file__))
LOGICAL = 72.0          # 逻辑坐标系：-36..36
SUPERSAMPLE = 4         # 超采样倍数，抗锯齿用

# 配色（对齐 Visio 2024 官方左侧方块的深蓝渐变）
BLUE_TOP = (35, 104, 196)       # #2368C4
BLUE_MID = (26, 93, 190)        # #1A5DBE
BLUE_BOTTOM = (17, 70, 172)     # #1146AC
BLUE_FLAT = (26, 93, 190)       # 小尺寸纯色 #1A5DBE
V_WHITE = (255, 255, 255)
BARS = [(168, 214, 246), (91, 165, 227), (26, 93, 190)]  # #A8D6F6 / #5BA5E3 / #1A5DBE 浓度差拉开
ARROW = (16, 63, 145)       # #103F91 深蓝三角（比第三条更深，可区分）
SHADOW = (6, 30, 60, 110)   # 投影

# 几何（逻辑坐标）
TILE = (-31, -18, 5, 18)    # 左侧正方形边长 36 = 图标总长 72 的一半，中心 x=-13 不变
TILE_R = 8
V_POINTS = [(-26, -13), (-19, -13), (-13, 0), (-7, -13), (0, -13), (-13, 13)]
BAR_X0, BAR_X1 = -16, 34    # 流程条左端伸到方块下面被盖住
BAR_H, BAR_R = 13, 3        # 加高、缩小圆角，保留长方形感
BAR_YS = [-24.5, -6.5, 11.5]  # 间距仍为 5
ARROW_TRIS = [[(16, -13.5), (26, -13.5), (21, -3.5)],
              [(16, 4.5), (26, 4.5), (21, 14.5)]]


def lerp(a, b, t):
    return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


def render(size):
    """渲染指定像素尺寸，返回 RGBA 图。"""
    n = int(size * SUPERSAMPLE)
    k = n / LOGICAL

    def p(v):
        return (v + 36) * k

    def box(b):
        return [p(b[0]), p(b[1]), p(b[2]), p(b[3])]

    def poly(pts):
        return [(p(x), p(y)) for x, y in pts]

    detail = 3 if size >= 128 else (2 if size >= 48 else 1)
    base = Image.new('RGBA', (n, n), (0, 0, 0, 0))

    # 1. 右侧流程条（最底层，左端被方块盖住）
    d = ImageDraw.Draw(base)
    for i, y0 in enumerate(BAR_YS):
        color = BARS[i] if detail >= 2 else BARS[1]
        d.rounded_rectangle(box((BAR_X0, y0, BAR_X1, y0 + BAR_H)),
                            radius=BAR_R * k, fill=color + (255,))

    # 2. 投影层：方块 + 三角箭头，统一偏移后模糊
    if detail >= 2:
        sh = Image.new('RGBA', (n, n), (0, 0, 0, 0))
        sd = ImageDraw.Draw(sh)
        off = (1.5 if detail >= 3 else 1) * k
        sd.rounded_rectangle([v + off for v in box(TILE)],
                             radius=TILE_R * k, fill=SHADOW)
        for tri in ARROW_TRIS:
            sd.polygon([(x + off, y + off) for x, y in poly(tri)], fill=SHADOW)
        blur = (1.5 if detail >= 3 else 0.8) * k
        sh = sh.filter(ImageFilter.GaussianBlur(radius=blur))
        base = Image.alpha_composite(base, sh)

    # 3. 左侧方块：大尺寸用官方深蓝竖向渐变，小尺寸纯色
    bx0, by0, bx1, by1 = box(TILE)
    if detail >= 2:
        mask = Image.new('L', (n, n), 0)
        ImageDraw.Draw(mask).rounded_rectangle(
            [bx0, by0, bx1, by1], radius=TILE_R * k, fill=255)
        grad = Image.new('RGBA', (n, n), (0, 0, 0, 0))
        gd = ImageDraw.Draw(grad)
        span = max(1, by1 - by0)
        for yy in range(int(by0), int(by1) + 1):
            t = (yy - by0) / span
            c = lerp(BLUE_TOP, BLUE_MID, t * 2) if t < 0.5 \
                else lerp(BLUE_MID, BLUE_BOTTOM, (t - 0.5) * 2)
            gd.line([(bx0, yy), (bx1, yy)], fill=c + (255,))
        grad.putalpha(ImageChops.multiply(grad.getchannel('A'), mask))
        base = Image.alpha_composite(base, grad)
    else:
        d.rounded_rectangle([bx0, by0, bx1, by1],
                            radius=TILE_R * k, fill=BLUE_FLAT + (255,))

    # 4. 白色 V + 深蓝三角箭头（上层）
    d = ImageDraw.Draw(base)
    d.polygon(poly(V_POINTS), fill=V_WHITE + (255,))
    for tri in ARROW_TRIS:
        d.polygon(poly(tri), fill=ARROW + (255,))

    return base.resize((size, size), Image.LANCZOS)


def write_ico(images, path):
    """手写 ICO 容器：每个尺寸嵌入各自的 PNG，避免从大图统一缩放。"""
    blobs = []
    for size, im in images:
        buf = io.BytesIO()
        im.save(buf, format='PNG', optimize=True)
        blobs.append((size, buf.getvalue()))

    out = io.BytesIO()
    out.write(struct.pack('<HHH', 0, 1, len(blobs)))
    offset = 6 + 16 * len(blobs)
    for size, data in blobs:
        b = 0 if size >= 256 else size
        out.write(struct.pack('<BBBBHHII', b, b, 0, 0, 1, 32, len(data), offset))
        offset += len(data)
    for _, data in blobs:
        out.write(data)
    with open(path, 'wb') as f:
        f.write(out.getvalue())


SVG = '''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 72 72" width="256" height="256">
  <defs>
    <linearGradient id="tile" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#2368C4"/>
      <stop offset="0.5" stop-color="#1A5DBE"/>
      <stop offset="1" stop-color="#1146AC"/>
    </linearGradient>
    <filter id="sh" x="-30%" y="-30%" width="160%" height="160%">
      <feDropShadow dx="1.5" dy="2" stdDeviation="1.5" flood-color="#061E3C" flood-opacity="0.45"/>
    </filter>
  </defs>
  <rect x="20" y="11.5" width="50" height="13" rx="3" fill="#A8D6F6"/>
  <rect x="20" y="29.5" width="50" height="13" rx="3" fill="#5BA5E3"/>
  <rect x="20" y="47.5" width="50" height="13" rx="3" fill="#1A5DBE"/>
  <g filter="url(#sh)"><rect x="5" y="18" width="36" height="36" rx="8" fill="url(#tile)"/></g>
  <path d="M10 23 L17 23 L23 36 L29 23 L36 23 L23 49 Z" fill="#FFFFFF"/>
  <g filter="url(#sh)">
    <path d="M52 22.5 L62 22.5 L57 32.5 Z" fill="#103F91"/>
    <path d="M52 40.5 L62 40.5 L57 50.5 Z" fill="#103F91"/>
  </g>
</svg>
'''


def main():
    sizes = [16, 24, 32, 48, 64, 128, 256]
    images = [(s, render(s)) for s in sizes]

    with open(os.path.join(HERE, 'VisioView.svg'), 'w', encoding='utf-8') as f:
        f.write(SVG)
    images[-1][1].save(os.path.join(HERE, 'VisioView-256.png'))
    write_ico(images, os.path.join(HERE, 'VisioView.ico'))

    for s, _ in images:
        print('rendered', s)
    print('ico bytes', os.path.getsize(os.path.join(HERE, 'VisioView.ico')))


if __name__ == '__main__':
    main()
