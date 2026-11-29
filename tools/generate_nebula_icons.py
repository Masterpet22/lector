"""Generate the small, consistent SVG action icons used by Nebula Reader."""

from pathlib import Path
from xml.etree import ElementTree


OUT = Path(__file__).resolve().parents[1] / "NebulaReader" / "Resources" / "Images"
INK = "#F5F3FF"
ACCENT = "#D884FF"

# The central silhouette always communicates the action. Tiny orbital accents are
# decorative and may be removed without changing the meaning of an icon.
ICONS = {
    "add": '<circle cx="16" cy="16" r="10"/><path d="M16 11v10M11 16h10"/><path d="M23 6l1-2 1 2 2 1-2 1-1 2-1-2-2-1z" stroke="none" fill="' + ACCENT + '"/>',
    "refresh": '<path d="M26 15a10 10 0 0 0-17-7l-3 3m0-5v5h5M6 17a10 10 0 0 0 17 7l3-3m0 5v-5h-5"/>',
    "manage": '<path d="M3 11V8a3 3 0 0 1 3-3h7l3 3h10a3 3 0 0 1 3 3v3M3 11h26l-2 13a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3z"/><circle cx="22" cy="20" r="3" stroke="' + ACCENT + '"/><path d="M22 15v2m0 6v2m-5-5h2m6 0h2" stroke="' + ACCENT + '"/>',
    "filter": '<path d="M4 7h24L19 17v8l-6 3V17z"/><circle cx="26" cy="5" r="1.4" stroke="none" fill="' + ACCENT + '"/>',
    "filter_clear": '<path d="M3 7h22L17 16v7l-5 3V16zM22 21l7 7m0-7-7 7"/>',
    "read": '<path d="M3 7c5-2 9-1 13 2 4-3 8-4 13-2v17c-5-2-9-1-13 2-4-3-8-4-13-2zM16 9v17"/><path d="m20 13 5 3-5 3z" fill="' + ACCENT + '" stroke="none"/>',
    "more": '<circle cx="7" cy="16" r="1.5" fill="' + INK + '"/><circle cx="16" cy="16" r="1.5" fill="' + INK + '"/><circle cx="25" cy="16" r="1.5" fill="' + INK + '"/>',
    "group_open": '<path d="M3 11V8a3 3 0 0 1 3-3h7l3 3h10a3 3 0 0 1 3 3v3M3 13h25l-3 14H6z"/><path d="M11 18v6m4-7v7m4-6v6" stroke="' + ACCENT + '"/>',
    "series_edit": '<path d="M4 6h7v20H4zM12 6h6v20h-6zM21 23l7-7 3 3-7 7-4 1z"/><path d="M20 6h6v7" stroke="' + ACCENT + '"/>',
    "back": '<path d="m17 6-10 10 10 10M8 16h19"/>',
    "library_arrow": '<path d="M3 8h4v18H3zM9 6h5v20H9zM16 9h4v17h-4zM23 11h5v15h-5zM2 28h27"/><path d="m22 4 3 3 3-3" stroke="' + ACCENT + '"/>',
    "details": '<path d="M7 3h13l5 5v10M20 3v6h5M7 3v26h10M11 14h9m-9 5h6"/><circle cx="23" cy="23" r="4" stroke="' + ACCENT + '"/><path d="m26 26 3 3" stroke="' + ACCENT + '"/>',
    "home": '<path d="M3 14 16 4l13 10M7 12v16h18V12M13 28v-9h6v9"/><circle cx="26" cy="5" r="1.3" stroke="none" fill="' + ACCENT + '"/>',
    "library": '<path d="M3 7h5v20H3zM10 5h6v22h-6zM18 8h5v19h-5zM25 11h4v16h-4zM2 29h28"/><path d="M12 10h2m6 3h1" stroke="' + ACCENT + '"/>',
    "metadata": '<path d="M4 6h15l8 8-13 13L4 17zM9 11h1"/><circle cx="23" cy="23" r="4" stroke="' + ACCENT + '"/><path d="m26 26 3 3" stroke="' + ACCENT + '"/>',
    "read_done": '<path d="M3 7c5-2 9-1 13 2 4-3 8-4 13-2v17c-5-2-9-1-13 2-4-3-8-4-13-2zM16 9v17"/><path d="m20 18 3 3 5-6" stroke="' + ACCENT + '"/>',
    "unread": '<path d="M3 7c5-2 9-1 13 2 4-3 8-4 13-2v17c-5-2-9-1-13 2-4-3-8-4-13-2zM16 9v17"/>',
    "stop": '<rect x="8" y="8" width="16" height="16" rx="2" fill="' + ACCENT + '" stroke="none"/>',
    "retry": '<path d="M26 15a10 10 0 0 0-17-7l-3 3m0-5v5h5M6 17a10 10 0 0 0 17 7l3-3m0 5v-5h-5"/><path d="M16 12v7m0 4v1" stroke="' + ACCENT + '"/>',
    "settings": '<path d="M14 3h4l1 4 3 1 4-2 3 4-3 3 1 3-1 3 3 3-3 4-4-2-3 1-1 4h-4l-1-4-3-1-4 2-3-4 3-3-1-3 1-3-3-3 3-4 4 2 3-1z"/><circle cx="16" cy="16" r="4" stroke="' + ACCENT + '"/>',
    "fullscreen_enter": '<path d="M4 12V4h8M20 4h8v8M28 20v8h-8M12 28H4v-8"/>',
    "fullscreen_exit": '<path d="M12 4v8H4M20 4v8h8M28 20h-8v8M4 20h8v8"/>',
    "export": '<path d="M5 19v9h22v-9M16 23V4m-6 6 6-6 6 6"/><path d="M5 19h7m8 0h7" stroke="' + ACCENT + '"/>',
    "import": '<path d="M5 19v9h22v-9M16 4v19m-6-6 6 6 6-6"/><path d="M5 19h7m8 0h7" stroke="' + ACCENT + '"/>',
    "scale_reset": '<path d="M26 13a10 10 0 1 0 0 6M26 7v6h-6"/><path d="M9 14h2v6m5-6c-2 0-2 6 0 6s2-6 0-6zm6 0c-2 0-2 6 0 6s2-6 0-6z" stroke="' + ACCENT + '" stroke-width="1.3"/>',
    "save_keys": '<circle cx="11" cy="13" r="6"/><path d="M16 17l10 10h3v-4l-3-1v-3h-3l-3-3"/><path d="m8 13 2 2 4-4" stroke="' + ACCENT + '"/>',
    "clear_cache": '<path d="M5 26h22M8 22l10-15 8 6-10 13H8zM16 10l8 6"/><path d="M3 9h3m21 13h2" stroke="' + ACCENT + '"/>',
    "folder_remove": '<path d="M3 10V7a3 3 0 0 1 3-3h7l3 3h10a3 3 0 0 1 3 3v16a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3zM11 19h10"/><path d="M24 17h5" stroke="' + ACCENT + '"/>',
    "go_page": '<path d="M7 3h13l5 5v21H7zM20 3v6h5M11 16h10m-10 5h7"/><path d="M12 11h4" stroke="' + ACCENT + '"/>',
    "reading_options": '<path d="M4 8h24M4 16h24M4 24h24"/><circle cx="11" cy="8" r="3" fill="' + INK + '"/><circle cx="21" cy="16" r="3" fill="' + ACCENT + '" stroke="' + INK + '"/><circle cx="13" cy="24" r="3" fill="' + INK + '"/>',
    "previous": '<path d="m20 5-11 11 11 11"/>',
    "next": '<path d="m12 5 11 11-11 11"/>',
    "bookmark_add": '<path d="M8 4h16v24l-8-6-8 6z"/>',
    "bookmark_remove": '<path d="M8 4h16v24l-8-6-8 6z" fill="' + ACCENT + '"/>',
    "close": '<path d="M7 7l18 18M25 7 7 25"/>',
    "chevron_down": '<path d="m6 12 10 10 10-10" stroke="' + ACCENT + '"/>',
    "lock": '<rect x="7" y="14" width="18" height="15" rx="3"/><path d="M11 14v-4a5 5 0 0 1 10 0v4"/><circle cx="16" cy="21" r="1" fill="' + ACCENT + '"/>',
    "thumbnails": '<rect x="3" y="3" width="11" height="11" rx="2"/><rect x="18" y="3" width="11" height="11" rx="2"/><rect x="3" y="18" width="11" height="11" rx="2"/><rect x="18" y="18" width="11" height="11" rx="2"/>',
    "layout_single": '<rect x="7" y="4" width="18" height="24" rx="2"/><path d="M11 10h10m-10 5h10" stroke="' + ACCENT + '"/>',
    "layout_spread": '<path d="M3 6c5-2 9-1 13 2 4-3 8-4 13-2v20c-5-2-9-1-13 2-4-3-8-4-13-2zM16 8v20"/>',
    "layout_continuous": '<rect x="8" y="2" width="16" height="9" rx="1"/><rect x="8" y="14" width="16" height="9" rx="1"/><path d="m13 25 3 4 3-4" stroke="' + ACCENT + '"/>',
    "fit": '<path d="M4 12V4h8m8 0h8v8M28 20v8h-8M12 28H4v-8M11 16h10"/>',
    "direction": '<path d="M4 10h24m-6-5 6 5-6 5M28 22H4m6-5-6 5 6 5"/>',
    "direction_comic": '<path d="M3 7c4-1 7-1 10 1 3-2 6-2 10-1v18c-4-1-7-1-10 1-3-2-6-2-10-1zM13 8v18"/><path d="M24 16h5m-3-3 3 3-3 3" stroke="' + ACCENT + '"/>',
    "direction_manga": '<path d="M9 7c4-1 7-1 10 1 3-2 6-2 10-1v18c-4-1-7-1-10 1-3-2-6-2-10-1zM19 8v18"/><path d="M8 16H3m3-3-3 3 3 3" stroke="' + ACCENT + '"/>',
    "filter_night": '<path d="M24 25A11 11 0 0 1 17 4a11 11 0 1 0 7 21z"/><circle cx="25" cy="7" r="1.3" fill="' + ACCENT + '" stroke="none"/>',
    "rotation_lock": '<path d="M25 12a10 10 0 0 0-17-3M7 4v5h5M7 20a10 10 0 0 0 5 5"/><rect x="17" y="18" width="12" height="11" rx="2"/><path d="M20 18v-3a3 3 0 0 1 6 0v3" stroke="' + ACCENT + '"/>',
    "reset_book": '<path d="M3 7c5-2 9-1 13 2 4-3 8-4 13-2v17c-5-2-9-1-13 2-4-3-8-4-13-2zM16 9v17"/><path d="M22 13a5 5 0 1 1-2 8m0 0v-4m0 4h4" stroke="' + ACCENT + '"/>',
}


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    for name, drawing in ICONS.items():
        svg = (
            '<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" '
            'viewBox="0 0 32 32" fill="none" '
            f'stroke="{INK}" stroke-width="2.1" '
            'stroke-linecap="round" stroke-linejoin="round">'
            f'{drawing}</svg>\n'
        )
        ElementTree.fromstring(svg)
        (OUT / f"nebula_{name}.svg").write_text(svg, encoding="utf-8")
    print(f"Generated {len(ICONS)} icons in {OUT}")


if __name__ == "__main__":
    main()
