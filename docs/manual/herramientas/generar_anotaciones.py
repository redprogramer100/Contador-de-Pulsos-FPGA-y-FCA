"""Genera las superposiciones numeradas y las tablas del manual de usuario.

Lee  docs/manual/img/anotaciones.json  y escribe, por cada captura,
     docs/manual/generado/<captura>-figura.tex  (TikZ: imagen + cajas + números)
     docs/manual/generado/<captura>-tabla.tex   (tabla «N.º · Elemento · Qué hace»)

No hay coordenadas escritas a mano: todo sale del JSON. Si un diseñador regenera
una captura y actualiza el JSON, basta con volver a ejecutar este script antes de
compilar (compilar.cmd lo hace solo).

Uso (desde cualquier carpeta):
    python -I docs/manual/herramientas/generar_anotaciones.py

Solo usa la biblioteca estándar de Python.
"""

from __future__ import annotations

import json
import math
import struct
import sys
import zlib
from pathlib import Path

RAIZ_MANUAL = Path(__file__).resolve().parent.parent
CARPETA_IMG = RAIZ_MANUAL / "img"
CARPETA_SALIDA = RAIZ_MANUAL / "generado"
ARCHIVO_JSON = CARPETA_IMG / "anotaciones.json"

# Ancho útil de la página en cm (debe ser <= \textwidth de manual-usuario.tex).
ANCHO_MAX_CM = 16.4
# Las capturas pequeñas (diálogos) se amplían para que se lean: cm por píxel mínimo.
CM_POR_PX_MIN = 0.0165
ANCHO_MIN_CM = 9.0
# Alto máximo de una captura en la página, para que quepa el título y el inicio de la tabla.
ALTO_MAX_CM = 10.5

RADIO_MM = 2.2          # radio de cada número
SEPARACION_MM = 0.7     # separación mínima entre dos números
FRACCION_REGION = 0.12  # una caja que ocupa más que esto de la imagen es una «región» (borde punteado)

# Elementos cuyo contenido se tapa (datos que no deben verse aunque sean de ejemplo).
# Se identifican por el nombre del elemento en el JSON; si no se encuentra, se avisa.
OCULTAR = {
    "18-codigos-recuperacion.png": {
        "nombre": "códigos de recuperación",
        "texto": "Códigos de ejemplo ocultos",
    },
}


# --------------------------------------------------------------------------- utilidades

def tamano_png(ruta: Path) -> tuple[int, int]:
    with ruta.open("rb") as f:
        cabecera = f.read(24)
    if cabecera[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError(f"{ruta.name} no es un PNG")
    return struct.unpack(">II", cabecera[16:24])


def luminancia_png(ruta: Path):
    """Decodifica un PNG de 8 bits no entrelazado a una matriz de luminancia (lista de bytearray).

    Sirve para no poner los números encima de texto o controles que no están en el JSON: se prefiere fondo liso.
    Devuelve None si el formato no es el habitual (entonces simplemente no se usa este criterio).
    """
    datos = ruta.read_bytes()
    pos, idat = 8, bytearray()
    ancho = alto = profundidad = tipo = entrelazado = None
    while pos < len(datos):
        largo, clase = struct.unpack(">I4s", datos[pos:pos + 8])
        cuerpo = datos[pos + 8:pos + 8 + largo]
        if clase == b"IHDR":
            ancho, alto, profundidad, tipo, _, _, entrelazado = struct.unpack(">IIBBBBB", cuerpo)
        elif clase == b"IDAT":
            idat += cuerpo
        elif clase == b"IEND":
            break
        pos += 12 + largo
    canales = {0: 1, 2: 3, 4: 2, 6: 4}.get(tipo)
    if profundidad != 8 or entrelazado != 0 or canales is None:
        return None
    crudo = zlib.decompress(bytes(idat))
    paso = ancho * canales
    previa = bytearray(paso)
    filas = []
    i = 0
    for _ in range(alto):
        filtro = crudo[i]
        linea = bytearray(crudo[i + 1:i + 1 + paso])
        i += 1 + paso
        if filtro == 1:
            for k in range(canales, paso):
                linea[k] = (linea[k] + linea[k - canales]) & 255
        elif filtro == 2:
            for k in range(paso):
                linea[k] = (linea[k] + previa[k]) & 255
        elif filtro == 3:
            for k in range(paso):
                izq = linea[k - canales] if k >= canales else 0
                linea[k] = (linea[k] + ((izq + previa[k]) >> 1)) & 255
        elif filtro == 4:
            for k in range(paso):
                a = linea[k - canales] if k >= canales else 0
                b = previa[k]
                c = previa[k - canales] if k >= canales else 0
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                pr = a if pa <= pb and pa <= pc else (b if pb <= pc else c)
                linea[k] = (linea[k] + pr) & 255
        previa = linea
        if canales >= 3:
            filas.append(bytearray((linea[k] * 3 + linea[k + 1] * 6 + linea[k + 2]) // 10 for k in range(0, paso, canales)))
        else:
            filas.append(bytearray(linea[0::canales]))
    return filas


def actividad(lum, x0, y0, x1, y1) -> float:
    """Desviación estándar de la luminancia en un rectángulo (píxeles): ~0 en fondo liso, alta sobre texto."""
    if lum is None:
        return 0.0
    alto, ancho = len(lum), len(lum[0])
    x0, x1 = max(0, int(x0)), min(ancho, int(x1) + 1)
    y0, y1 = max(0, int(y0)), min(alto, int(y1) + 1)
    if x1 <= x0 or y1 <= y0:
        return 0.0
    paso = max(1, (x1 - x0) // 14)
    valores = [lum[y][x] for y in range(y0, y1, paso) for x in range(x0, x1, paso)]
    m = sum(valores) / len(valores)
    return math.sqrt(sum((v - m) ** 2 for v in valores) / len(valores))


_ESCAPES = {
    "\\": r"\textbackslash{}", "&": r"\&", "%": r"\%", "$": r"\$", "#": r"\#",
    "_": r"\_", "{": r"\{", "}": r"\}", "~": r"\textasciitilde{}", "^": r"\textasciicircum{}",
}


def tex(texto: str) -> str:
    return "".join(_ESCAPES.get(c, c) for c in texto)


def f(v: float) -> str:
    return (f"{v:.3f}".rstrip("0").rstrip(".")) or "0"


def solape(a, b) -> float:
    """Área de intersección de dos rectángulos (x, y, ancho, alto)."""
    ax, ay, aw, ah = a
    bx, by, bw, bh = b
    w = min(ax + aw, bx + bw) - max(ax, bx)
    h = min(ay + ah, by + bh) - max(ay, by)
    return w * h if w > 0 and h > 0 else 0.0


def punto_mas_cercano(caja, px, py):
    x, y, w, h = caja
    return min(max(px, x), x + w), min(max(py, y), y + h)


# --------------------------------------------------------------------------- colocación

def colocar_marcas(elementos, ancho_mm, alto_mm, lum=None, px_por_mm=(1.0, 1.0)):
    """Devuelve, por elemento, (cx, cy, con_linea) en mm (origen arriba a la izquierda)."""
    r = RADIO_MM
    d_min = 2 * r + SEPARACION_MM
    area_img = ancho_mm * alto_mm
    cajas = [e["_caja_mm"] for e in elementos]
    regiones = [c[2] * c[3] > FRACCION_REGION * area_img for c in cajas]
    puntos = [e["_punto_mm"] for e in elementos]

    colocadas: dict[int, tuple[float, float, bool]] = {}
    lineas: list[tuple[float, float, float, float]] = []

    # Primero las cajas pequeñas (tienen menos sitio), después las regiones grandes.
    orden = sorted(range(len(elementos)), key=lambda i: (regiones[i], cajas[i][2] * cajas[i][3]))

    for i in orden:
        bx, by, bw, bh = cajas[i]
        px, py = puntos[i]
        cx, cy = bx + bw / 2, by + bh / 2
        candidatos = [
            (bx, by), (bx + bw, by),                      # esquinas superiores
            (bx - r - 0.4, cy), (bx + bw + r + 0.4, cy),  # a los lados, por fuera
            (bx, by + bh), (bx + bw, by + bh),            # esquinas inferiores
            (cx, by - r - 0.4), (cx, by + bh + r + 0.4),  # encima / debajo, por fuera
        ]
        if regiones[i]:
            # En una región grande, el número va dentro, cerca de la esquina superior izquierda.
            candidatos = [(bx + r + 1.2, by + r + 1.2), (bx + bw - r - 1.2, by + r + 1.2), (px, py)] + candidatos
        else:
            candidatos.append((px, py))
        opciones = [(x, y, False, k * 0.15) for k, (x, y) in enumerate(candidatos)]
        # Marcas desplazadas con línea guía al punto.
        for dist in (7.0, 10.0, 14.0, 19.0, 25.0):
            for k in range(24):
                ang = 2 * math.pi * k / 24
                opciones.append((px + dist * math.cos(ang), py + dist * math.sin(ang), True, 4.0 + 0.25 * dist))

        mejor = None
        for x, y, linea, base in opciones:
            if not (r * 0.6 <= x <= ancho_mm - r * 0.6 and r * 0.6 <= y <= alto_mm - r * 0.6):
                continue
            if any(math.hypot(x - ox, y - oy) < d_min for (ox, oy, _) in colocadas.values()):
                continue
            cuadro = (x - r, y - r, 2 * r, 2 * r)
            area_c = (2 * r) ** 2
            coste = base
            for j, caja in enumerate(cajas):
                if regiones[j]:
                    continue
                s = solape(cuadro, caja) / area_c
                coste += (2.0 if j == i else 8.0) * s
            for j, (qx, qy) in enumerate(puntos):
                if j != i and math.hypot(x - qx, y - qy) < r + 0.8:
                    coste += 6.0
            # Prefiere fondo liso: penaliza tapar texto o controles que no están en el JSON.
            kx, ky = px_por_mm
            coste += 3.0 * min(actividad(lum, (x - r) * kx, (y - r) * ky, (x + r) * kx, (y + r) * ky) / 35.0, 1.5)
            if linea:
                # Evita que la línea guía atraviese otros números ya colocados.
                for (ox, oy, _) in colocadas.values():
                    if distancia_segmento(ox, oy, x, y, px, py) < r + 0.3:
                        coste += 5.0
            if mejor is None or coste < mejor[0]:
                mejor = (coste, x, y, linea)
        if mejor is None:  # sin sitio: se pone en el punto y se avisa
            print(f"  aviso: sin sitio libre para el elemento {elementos[i]['n']}", file=sys.stderr)
            mejor = (0, px, py, False)
        _, x, y, linea = mejor
        colocadas[i] = (x, y, linea)
        if linea:
            lineas.append((x, y, px, py))
    return [colocadas[i] for i in range(len(elementos))], regiones


def distancia_segmento(qx, qy, ax, ay, bx, by):
    vx, vy = bx - ax, by - ay
    l2 = vx * vx + vy * vy
    t = 0.0 if l2 == 0 else max(0.0, min(1.0, ((qx - ax) * vx + (qy - ay) * vy) / l2))
    return math.hypot(qx - (ax + t * vx), qy - (ay + t * vy))


# --------------------------------------------------------------------------- generación

def procesar(captura: dict, avisos: list[str]) -> str:
    nombre = captura["imagen"]
    ruta = CARPETA_IMG / nombre
    if not ruta.exists():
        avisos.append(f"{nombre}: la imagen no existe; se omite")
        return ""
    png_w, png_h = tamano_png(ruta)
    ancho_json, alto_json = captura["ancho"], captura["alto"]
    if abs(png_w / png_h - ancho_json / alto_json) > 0.01:
        avisos.append(f"{nombre}: la proporción del PNG ({png_w}x{png_h}) no coincide con el JSON "
                      f"({ancho_json}x{alto_json}); las marcas pueden quedar desplazadas")

    ancho_cm = min(ANCHO_MAX_CM, max(ANCHO_MIN_CM, ancho_json * CM_POR_PX_MIN))
    alto_cm = ancho_cm * png_h / png_w
    if alto_cm > ALTO_MAX_CM:
        alto_cm = ALTO_MAX_CM
        ancho_cm = alto_cm * png_w / png_h
    sx = ancho_cm * 10 / ancho_json   # mm por píxel del JSON
    sy = alto_cm * 10 / alto_json

    elementos = sorted(captura["elementos"], key=lambda e: e["n"])
    for e in elementos:
        c = e["caja"]
        e["_caja_mm"] = (c["x"] * sx, c["y"] * sy, c["ancho"] * sx, c["alto"] * sy)
        e["_punto_mm"] = (e["x"] * sx, e["y"] * sy)

    lum = luminancia_png(ruta)
    posiciones, regiones = colocar_marcas(elementos, ancho_cm * 10, alto_cm * 10, lum,
                                          (png_w / (ancho_cm * 10), png_h / (alto_cm * 10)))

    def cm(xmm, ymm):  # mm (y hacia abajo) -> coordenadas TikZ en cm (y hacia arriba)
        return f"({f(xmm / 10)},{f(-ymm / 10)})"

    tapar = OCULTAR.get(nombre)
    lineas = [
        f"% Generado por herramientas/generar_anotaciones.py desde img/anotaciones.json ({nombre}). No editar a mano.",
        r"\begin{tikzpicture}[x=1cm,y=1cm]",
        rf"\node[anchor=north west,inner sep=0pt] at (0,0) {{\includegraphics[width={f(ancho_cm)}cm,height={f(alto_cm)}cm]{{{nombre}}}}};",
        rf"\draw[capturamarco] (0,0) rectangle ({f(ancho_cm)},{f(-alto_cm)});",
    ]
    if tapar:
        objetivo = next((e for e in elementos if tapar["nombre"] in e["nombre"].lower()), None)
        if objetivo is None:
            avisos.append(f"{nombre}: no se encontró el elemento «{tapar['nombre']}» que hay que tapar")
        else:
            x, y, w, h = objetivo["_caja_mm"]
            lineas.append(rf"\fill[tapado] {cm(x, y)} rectangle {cm(x + w, y + h)};")
            lineas.append(rf"\node[tapadotexto] at {cm(x + w / 2, y + h / 2)} {{{tex(tapar['texto'])}}};")
    for e, region in zip(elementos, regiones):
        x, y, w, h = e["_caja_mm"]
        estilo = "cajaregion" if region else "cajaelemento"
        lineas.append(rf"\draw[{estilo}] {cm(x, y)} rectangle {cm(x + w, y + h)};")
    for e, (mx, my, linea) in zip(elementos, posiciones):
        if linea:
            # La línea guía llega al borde más cercano de la caja del elemento.
            qx, qy = punto_mas_cercano(e["_caja_mm"], mx, my)
            lineas.append(rf"\draw[guiafondo] {cm(mx, my)} -- {cm(qx, qy)};")
            lineas.append(rf"\draw[guia] {cm(mx, my)} -- {cm(qx, qy)};")
            lineas.append(rf"\fill[guiapunto] {cm(qx, qy)} circle (0.55mm);")
    for e, (mx, my, _) in zip(elementos, posiciones):
        lineas.append(rf"\node[marca] at {cm(mx, my)} {{\NumMarca{{{e['n']}}}}};")
    lineas.append(r"\end{tikzpicture}")
    (CARPETA_SALIDA / f"{Path(nombre).stem}-figura.tex").write_text("\n".join(lineas) + "\n", encoding="utf-8")

    filas = [
        f"% Generado por herramientas/generar_anotaciones.py desde img/anotaciones.json ({nombre}). No editar a mano.",
        r"\begin{TablaElementos}",
    ]
    for e in elementos:
        filas.append(rf"\FilaElemento{{{e['n']}}}{{{tex(e['nombre'])}}}{{{tex(e['descripcion'])}}}")
    filas.append(r"\end{TablaElementos}")
    (CARPETA_SALIDA / f"{Path(nombre).stem}-tabla.tex").write_text("\n".join(filas) + "\n", encoding="utf-8")

    con_linea = sum(1 for p in posiciones if p[2])
    return f"{nombre}: {len(elementos)} elementos, {f(ancho_cm)} x {f(alto_cm)} cm, {con_linea} con línea guía"


def main() -> int:
    if not ARCHIVO_JSON.exists():
        print(f"No se encuentra {ARCHIVO_JSON}", file=sys.stderr)
        return 1
    capturas = json.loads(ARCHIVO_JSON.read_text(encoding="utf-8"))
    CARPETA_SALIDA.mkdir(exist_ok=True)
    avisos: list[str] = []
    for captura in capturas:
        resumen = procesar(captura, avisos)
        if resumen:
            print(resumen)
    for a in avisos:
        print(f"AVISO: {a}", file=sys.stderr)
    print(f"{len(capturas)} capturas procesadas -> {CARPETA_SALIDA}")
    return 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    sys.exit(main())
