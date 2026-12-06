"""
docbuild.py — собирает DOCX-презентацию парка ВЭУ: описание типа, восемь
состояний с рендерами, разрезы конструкций (лестница, площадка, дверь,
гондола), лист текстур, характеристики и импорт в Unity.

Запуск: python3 tools/wtg/docbuild.py
"""
from __future__ import annotations

import json
import os
import sys

from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml.ns import qn
from docx.shared import Cm, Pt, RGBColor
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
DOCS = os.path.join(REPO, "docs", "preview")
OUT = os.path.join(REPO, "docs", "WTG-Park-NW3.docx")
TEX_DIR = os.path.join(REPO, "Assets", "WindTurbinePark", "Textures")

ACCENT = RGBColor(0xA8, 0x50, 0x3F)
GREY = RGBColor(0x55, 0x5B, 0x60)

STATE_TITLES = {
    1: "новая",
    2: "обкатанная",
    3: "на профилактике",
    4: "рабочая",
    5: "потёртая",
    6: "с подтёками",
    7: "запущенная",
    8: "требует ремонта",
}


def set_cell_bg(cell, hex_color: str):
    tcPr = cell._tc.get_or_add_tcPr()
    shd = tcPr.makeelement(qn("w:shd"), {})
    shd.set(qn("w:val"), "clear")
    shd.set(qn("w:color"), "auto")
    shd.set(qn("w:fill"), hex_color)
    tcPr.append(shd)


def h1(doc, text):
    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(16)
    p.paragraph_format.space_after = Pt(6)
    r = p.add_run(text)
    r.bold = True
    r.font.size = Pt(17)
    r.font.color.rgb = RGBColor(0x1F, 0x2A, 0x33)
    return p


def h2(doc, text):
    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(12)
    p.paragraph_format.space_after = Pt(4)
    r = p.add_run(text)
    r.bold = True
    r.font.size = Pt(12.5)
    r.font.color.rgb = RGBColor(0x2A, 0x36, 0x40)
    return p


def lead(doc, text, size=10.5, color=None, italic=False):
    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(6)
    r = p.add_run(text)
    r.font.size = Pt(size)
    r.italic = italic
    if color is not None:
        r.font.color.rgb = color
    return p


def bullet(doc, text, size=10):
    p = doc.add_paragraph(style="List Bullet")
    p.paragraph_format.space_after = Pt(2)
    r = p.add_run(text)
    r.font.size = Pt(size)
    return p


def picture(doc, path, width_cm=16.0, caption=None):
    if not os.path.exists(path):
        lead(doc, f"[нет файла {os.path.basename(path)}]", color=ACCENT, italic=True)
        return
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.space_before = Pt(4)
    p.paragraph_format.space_after = Pt(2)
    p.paragraph_format.keep_with_next = True      # подпись не отрывается от рендера
    p.add_run().add_picture(path, width=Cm(width_cm))
    if caption:
        c = doc.add_paragraph()
        c.alignment = WD_ALIGN_PARAGRAPH.CENTER
        c.paragraph_format.space_after = Pt(10)
        r = c.add_run(caption)
        r.font.size = Pt(8.5)
        r.font.color.rgb = GREY
        r.italic = True


def table(doc, headers, rows, widths=None, header_bg="2A363F"):
    t = doc.add_table(rows=1, cols=len(headers))
    t.style = "Table Grid"
    t.alignment = WD_TABLE_ALIGNMENT.CENTER
    hdr = t.rows[0].cells
    for i, htxt in enumerate(headers):
        hdr[i].text = ""
        run = hdr[i].paragraphs[0].add_run(htxt)
        run.bold = True
        run.font.size = Pt(9)
        run.font.color.rgb = RGBColor(0xFF, 0xFF, 0xFF)
        set_cell_bg(hdr[i], header_bg)
    for row in rows:
        cells = t.add_row().cells
        for i, val in enumerate(row):
            cells[i].text = ""
            run = cells[i].paragraphs[0].add_run(str(val))
            run.font.size = Pt(9)
    if widths:
        for row in t.rows:
            for i, w in enumerate(widths):
                row.cells[i].width = Cm(w)
    return t


def main():
    manifest = json.load(open(os.path.join(
        REPO, "Assets", "WindTurbinePark", "wtg_manifest.json")))
    machines = {t["id"]: t for t in manifest["turbines"]}

    doc = Document()
    # поля страницы
    for s in doc.sections:
        s.top_margin = Cm(2.0)
        s.bottom_margin = Cm(2.0)
        s.left_margin = Cm(2.2)
        s.right_margin = Cm(2.0)

    style = doc.styles["Normal"]
    style.font.name = "Calibri"
    style.font.size = Pt(10.5)

    # ---------------- титул ----------------
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.space_before = Pt(60)
    r = p.add_run("NORDWIND NW-3")
    r.bold = True
    r.font.size = Pt(34)
    r.font.color.rgb = RGBColor(0x1F, 0x2A, 0x33)

    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = p.add_run("Ветроэнергетическая установка: один тип, восемь состояний")
    r.font.size = Pt(14)
    r.font.color.rgb = ACCENT

    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = p.add_run("Парк ВЭУ для игры · ассеты, текстуры, конструкции, импорт в Unity")
    r.font.size = Pt(10.5)
    r.font.color.rgb = GREY

    picture(doc, os.path.join(DOCS, "overview.png"), 16.5,
            "Обзор: восемь машин одного типа, отличаются только состоянием")

    doc.add_page_break()

    # ---------------- тип ----------------
    h1(doc, "1. Тип машины")
    lead(doc, "Все восемь установок — один и тот же тип Nordwind NW-3: "
              "одинаковая геометрия, одинаковая гондола и ротор, один окрас. "
              "Игрок всегда узнаёт эту машину по силуэту и по крупному красному "
              "номеру на башне, а состояние читается по текстурам корпуса.")
    table(doc,
          ["Параметр", "Значение"],
          [["Высота башни", "30 м (4 секции, коническая обечайка)"],
           ["Номер на башне", "красная цифра 2.7 м, 10.25–12.95 м, над дверью"],
           ["Диаметр ротора", "42 м, 3 лопасти, хорда 1.55 м"],
           ["Гондола", "6.0 × 2.3 × 2.45 м, бочкообразная"],
           ["Ступица", "Ø1.85 м, обтекатель + обтекатель-спиннер"],
           ["Окрас корпуса", "светло-серый RAL 7035, красная полоса-айдентика"],
           ["Фундамент", "восьмигранная плита + гравийная отсыпка"],
           ["Треугольников на модель", "10 700 – 12 000 (LOD0)"],
           ["Формат", "Collada .dae, метры, Y-up, MeshCollider в Unity"]],
          widths=[5.0, 11.5])
    lead(doc, "Геометрия строится кодом: пропорции типа заданы одним блоком "
              "параметров, поэтому восемь моделей — буквально одна машина, "
              "прогнанная через разные состояния.", size=9.5, color=GREY)

    h2(doc, "Номер на корпусе")
    lead(doc, "У каждой машины на обечайке — крупный красный номер парка "
              "(2.7 м по высоте, от 10.25 до 12.95 м). Цифра не наклеена "
              "табличкой: она «впечена» в ту же текстуру краски, что и "
              "корпус, поэтому панель не выделяется прямоугольником и "
              "пошарпанность цифры совпадает с износом башни. Номер нанесён "
              "с лицевой стороны, над дверью, и не задевает площадки "
              "обслуживания.")
    picture(doc, os.path.join(DOCS, "detail_number.png"), 13.5,
            "Номер на обечайке: крупная красная цифра, часть окраса корпуса")

    # ---------------- состояния ----------------
    h1(doc, "2. Восемь состояний")
    lead(doc, "Уровень износа — единая шкала 0…3. Ноль сделан «как с завода»: "
              "без ржавчины, потёков и трещин. Дальше растут пыль на кромках, "
              "дождевые подтёки, ржавые точки по клёпкам, мох на бетоне.")

    for idx in range(1, 9):
        m = machines[idx]
        h2(doc, f"{idx}. NW-3 — {STATE_TITLES[idx]}   ·   износ {m['wear']}/3, "
                f"{m['triangles']} треугольников")
        lead(doc, m["notes"], size=9.5)
        picture(doc, os.path.join(DOCS, f"wtg_{idx:02d}.png"), 10.2,
                f"WTG_{idx:02d} · NW-3, состояние «{STATE_TITLES[idx]}»")
        if idx % 2 == 0:
            doc.add_page_break()

    doc.add_page_break()
    h1(doc, "3. Разница состояний в одном кадре")
    picture(doc, os.path.join(DOCS, "states.png"), 16.5,
            "Номер — часть окраса: новая (1), на профилактике (3), потёртая (5), требует ремонта (8)")

    # ---------------- конструкции ----------------
    doc.add_page_break()
    h1(doc, "4. Конструкция и внешние подвижные детали")
    lead(doc, "По лестницам и площадкам можно лазить, поэтому они проработаны "
              "не «нарисованными», а собранными из реальных деталей: тетивы, "
              "ступени через 30 см, скобы, обруч-клетка, настил, перила, раскосы.")

    h2(doc, "Лестница")
    bullet(doc, "Два профиля-тетивы по краям, ступени через 300 мм.")
    bullet(doc, "Скобы крепления к башне по всей высоте — с шагом 1.55 м.")
    bullet(doc, "Обруч безопасности: 4 продольных прутка и кольца через 1 м.")
    bullet(doc, "В манифесте заданы низ, направление, высота и ширина — "
                "зона лазания в Unity создаётся автоматически, подгонять вручную не нужно.")
    bullet(doc, "У подножия — бетонный настил, отбойники и поручни.")

    h2(doc, "Площадки обслуживания")
    bullet(doc, "Три площадки на башне — кольцо решётчатого настила вокруг обечайки.")
    bullet(doc, "Проём под выход с лестницы, перила с двух сторон, раскосы снизу.")
    bullet(doc, "На каждой — прожектор; наверху — площадка на крыле гондолы.")

    h2(doc, "Гондола и кран-балка")
    bullet(doc, "Корпус с обтекателем, люк обслуживания, поручни с проёмом.")
    bullet(doc, "Кран-балка с лебёдкой, крюком и противовесом — поворотный узел.")
    bullet(doc, "Вентиляционные жабры, решётка охлаждения, авиационные огни, "
                "молниеприёмник, метеостойка с анемометром и флюгером.")

    picture(doc, os.path.join(DOCS, "detail_ladder.png"), 14.0,
            "Лестница: тетивы, ступени, скобы крепления и обруч-клетка")
    doc.add_page_break()
    picture(doc, os.path.join(DOCS, "detail_platform.png"), 14.0,
            "Площадка-кольцо: настил, перила с проёмом, раскосы, прожектор")
    doc.add_page_break()
    picture(doc, os.path.join(DOCS, "detail_door.png"), 14.0,
            "Вход: дверь с рамой и порогом, ступень, козырёк, фонарь, знаки, шкаф")
    doc.add_page_break()
    picture(doc, os.path.join(DOCS, "detail_nacelle.png"), 14.0,
            "Гондола: обтекатель, кран-балка, площадка на крыле, комли лопастей")

    # ---------------- текстуры ----------------
    doc.add_page_break()
    h1(doc, "5. Текстуры")
    lead(doc, "Процедурные текстуры в ретро-ключе: 64/128/256 пикселей, "
              "квантование до 5 бит на канал с упорядоченным дизерингом "
              "Байера 4×4, Nearest-фильтрация, бесшовный повтор. Один и тот же "
              "генератор даёт диапазон износа: от чистой краски до подтёков и мха.")
    picture(doc, os.path.join(DOCS, "textures.png"), 8.0,
            "Представители семейств: краска, лопасть, бетон, площадка, настил, полоса, знаки")

    # отдельные плитки из папки Textures (краска по уровням износа)
    h2(doc, "Как меняется краска башни по уровням износа")
    tiles = []
    for w in (0, 1, 2, 3):
        path = os.path.join(TEX_DIR, f"paint_offwhite_{w}.png")
        if os.path.exists(path):
            tiles.append((w, path))
    if tiles:
        t = doc.add_table(rows=2, cols=len(tiles))
        t.alignment = WD_TABLE_ALIGNMENT.CENTER
        for i, (w, path) in enumerate(tiles):
            cell = t.rows[0].cells[i]
            cell.paragraphs[0].alignment = WD_ALIGN_PARAGRAPH.CENTER
            cell.paragraphs[0].add_run().add_picture(path, width=Cm(3.6))
            cap = t.rows[1].cells[i].paragraphs[0]
            cap.alignment = WD_ALIGN_PARAGRAPH.CENTER
            r = cap.add_run(f"износ {w}")
            r.font.size = Pt(8.5)
            r.font.color.rgb = GREY

    # ---------------- узлы и импорт ----------------
    doc.add_page_break()
    h1(doc, "6. Узлы для анимации и импорт в Unity")
    lead(doc, "Неподвижные части слиты в один меш (около 60 узлов превращаются "
              "в 8 объектов на машину), а всё, что двигается, осталось "
              "отдельными узлами с понятными именами.")
    table(doc,
          ["Узел", "Что делает", "Как анимируется"],
          [["yaw", "поворот гондолы по ветру", "вращение вокруг Y"],
           ["rotor", "вращение ротора", "вращение вокруг оси Z"],
           ["blade_0…2", "pitch лопасти", "поворот узла-держателя"],
           ["tower_door", "створка двери", "шарнир на краю, 95°"],
           ["nacelle_hatch", "люк на крыле", "петля, 75°"],
           ["crane_boom", "кран-балка", "поворот вокруг Y"],
           ["anemometer_rotor, vane_rotor", "чашки и флюгер", "постоянное вращение"],
           ["gate_n, gate_s", "ворота площадки", "шарнир, 100°"]],
          widths=[4.6, 6.2, 5.7])

    h2(doc, "Порядок работы")
    bullet(doc, "Скопировать папку Assets/WindTurbinePark в проект Unity (2021.3+).")
    bullet(doc, "Меню Tools → ВЭУ → «1. Настроить текстуры и материалы»: "
                "Point-фильтр, без сжатия, материалы на шейдере RetroPS1.")
    bullet(doc, "«2. Собрать префабы с контроллерами»: MeshCollider, "
                "WindTurbineController, DoorController, зоны лазания, точка спавна.")
    bullet(doc, "«3. Выставить сцену с парком»: восемь машин на карте 6.4 × 6.4 км "
                "(в среднем больше километра друг от друга), свет, туман, "
                "небо с движущимися облаками (ParkSky) и время суток по "
                "реальным часам (DaylightCycle).")
    bullet(doc, "Трава: одиночные травинки высотой 2.5 м, гнутся по шагам вдоль "
                "стебля под общий ветер и приминаются у ног игрока; на карте "
                "6.4 км чанки строятся только вокруг игрока.")
    bullet(doc, "Управление в прототипе: WASD, Shift — бег, E — взяться за "
                "лестницу, W/S — вверх/вниз.")

    h2(doc, "Что где лежит")
    table(doc,
          ["Путь", "Содержимое"],
          [["Assets/WindTurbinePark/Models", "WTG_01…08.dae, иерархия узлов"],
           ["Assets/WindTurbinePark/Textures", "108 текстур 64/128/256 px"],
           ["Assets/WindTurbinePark/Shaders", "RetroPS1, GrassTuft, ParkSky (облака)"],
           ["Assets/WindTurbinePark/Scripts", "движение, лазание, двери, ветер, "
                                               "трава, небо и время суток"],
           ["Assets/WindTurbinePark/Editor", "импорт материалов, префабов, сцены"],
           ["Assets/WindTurbinePark/wtg_manifest.json", "габариты, узлы, лестницы, износ"],
           ["tools/wtg", "генератор: геометрия, текстуры, экспорт"],
           ["web", "интерактивное превью (Three.js), ходьба и лазание"]],
          widths=[6.6, 9.9])

    # ---------------- финал ----------------
    doc.add_page_break()
    h1(doc, "7. Что можно доработать")
    bullet(doc, "Внутренности башни: лестничный ствол, кабельные стояки, "
                "оборудование в гондоле.")
    bullet(doc, "Анимация троса крюка кран-балки.")
    bullet(doc, "Морское исполнение (переходная часть, boat landing) или "
                "зимний декор со снегом на площадках.")
    bullet(doc, "Ремонт как игровая механика: подмена материала на более "
                "свежий уровень износа.")

    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.space_before = Pt(24)
    r = p.add_run("Все изображения в документе — программный рендер тех же "
                  "моделей и текстур, что лежат в Assets.")
    r.font.size = Pt(9)
    r.font.color.rgb = GREY
    r.italic = True

    doc.save(OUT)
    print("docx:", OUT, round(os.path.getsize(OUT) / 1024), "КБ")


if __name__ == "__main__":
    main()
