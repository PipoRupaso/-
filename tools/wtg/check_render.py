"""Статические инварианты рендера v14. НЕ заменяют импорт и запуск Unity.

Ловят конкретные регрессии, которые уже были на скриншотах: исчезновение травы
из-за ошибочного LOD, купол за farClipPlane, отсутствие низкоразрешённого RT,
неверные Additional Light shadowCoord и слишком высокий торс относительно глаз.
"""
from pathlib import Path
import re
import sys

from PIL import Image

ROOT = Path(__file__).resolve().parents[2] / "Assets" / "WindTurbinePark"


def read(rel):
    return (ROOT / rel).read_text(encoding="utf-8")


def code_only(src):
    src = re.sub(r"/\*.*?\*/", "", src, flags=re.S)
    src = re.sub(r"//[^\n]*", "", src)
    return src


def main():
    problems = []

    def need(condition, message):
        if not condition:
            problems.append(message)

    cells = read("Scripts/GrassCells.cs")
    grass_shader = read("Shaders/GrassTuft.shader")
    grass = read("Scripts/GrassInstancer.cs")
    post = read("Scripts/RetroPost.cs")
    post_shader = read("Shaders/RetroPost.shader")
    sky = read("Scripts/ParkSky.cs")
    rig = read("Scripts/FirstPersonRig.cs")
    body = read("Scripts/FirstPersonBody.cs")
    surface = read("Shaders/RetroPS1.shader")

    # Баланс шейдеров — дешёвая защита от обрезанного HLSL/CG.
    for name, src in (("GrassTuft", grass_shader), ("RetroPost", post_shader), ("RetroPS1", surface)):
        code = code_only(src)
        need(code.count("{") == code.count("}"), f"{name}: несбалансированные скобки")
        need(code.count("(") == code.count(")"), f"{name}: несбалансированные скобки вызовов")

    need("0f, // всё поле использует основной ярус" in cells,
         "GrassCells: номер кандидата снова кодируется как LOD")
    need("_GrassMatrix[v.iid * 2 + 0]" in grass_shader and
         "_GrassMatrix[v.iid * 2 + 1]" in grass_shader,
         "GrassTuft: раскладка StructuredBuffer должна читать два float4 на кустик")
    need("lodFade" not in grass_shader and "lodScale" not in grass_shader,
         "GrassTuft: LOD не должен уменьшать или удалять кустики")
    need(grass_shader.count('Name "UniversalForward"') == 1 and
         grass_shader.count('Tags { "LightMode"="ForwardBase" }') == 1,
         "GrassTuft: должны сохраняться URP- и Built-in-проходы")
    need("_material.enableInstancing = true;" in grass,
         "GrassInstancer: GPU instancing должен быть явно включён")
    need("p.y *= 1.0 - carPress;" in grass_shader and
         "p.y *= 1.0 - push * 0.72;" in grass_shader,
         "GrassTuft: машина и игрок должны прижимать траву, а не удалять её")
    for i in range(8):
        path = ROOT / "Textures" / f"tuft_{i}.png"
        need(path.is_file(), f"нет текстуры {path.name}")
        if path.is_file():
            im = Image.open(path).convert("RGBA")
            alpha = im.getchannel("A")
            opaque = sum(v > 110 for v in alpha.tobytes()) / (im.width * im.height)
            need(0.04 < opaque < 0.65, f"{path.name}: подозрительное покрытие альфы {opaque:.3f}")

    need("Screen.width / scale" in post and "Screen.height / scale" in post,
         "RetroPost: камера должна рендерить в низкое разрешение, а не только сэмплить")
    need("filterMode = FilterMode.Point" in post,
         "RetroPost: низкоразрешённый кадр должен увеличиваться без размытия")
    need("if (settingsRevision >= 1) return;" in post,
         "RetroPost: миграция не должна перезаписывать пользовательские значения при каждом Play")
    need("dither" in post_shader, "RetroPost: потерян лёгкий ретро-дизеринг")

    need("cam.farClipPlane * 0.85f" in sky and "transform.position = cam.transform.position" in sky,
         "ParkSky: купол должен окружать камеру и оставаться внутри far clip")
    need("new Vector3(0f, eyeHeight, 0f)" in rig and "backgroundColor = Color.black" in rig,
         "FirstPersonRig: нужны глаза на eyeHeight и чёрный запасной фон")
    torso = re.search(r'"coverall torso", new Vector3\(0f, ([\d.]+)f, ([\d.]+)f\)', body)
    need(torso is not None, "FirstPersonBody: не найден торс")
    if torso:
        need(float(torso.group(1)) < 1.55, "FirstPersonBody: верх торса слишком близок к глазам")
        need(float(torso.group(2)) > 0.1, "FirstPersonBody: грудь должна быть перед оптической осью")
    need('"neck and back of head", new Vector3(0f, 1.60f, -0.055f)' in body,
         "FirstPersonBody: затылок должен находиться за оптической осью")

    need("GetAdditionalLight(li, i.worldPos, half4(1, 1, 1, 1))" not in surface,
         "RetroPS1: нельзя подставлять единицу вместо координат теней дополнительного света")
    need("lerp(0.30, 1.0, mainLight.shadowAttenuation)" in surface,
         "RetroPS1: нужен мягкий Lambert с сохранением тени")

    if problems:
        for p in problems:
            print("ОШИБКА:", p)
        print(f"render-check: проблем {len(problems)}")
        return 1
    print("render-check: OK (трава, пикселизация, небо, тело, свет; это не проверка Unity)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
