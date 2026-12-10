"""Clicks through the Angular app in a headless browser: upload, analyze, Ask AI, the classic page and the
other tabs; saves screenshots and fails on browser console errors.

    python tools/ui_smoke.py http://127.0.0.1:5100 <data file> <screenshot folder>
"""
import sys
from playwright.sync_api import sync_playwright

base, data_file, shots = sys.argv[1], sys.argv[2], sys.argv[3]
errors = []
with sync_playwright() as p:
    b = p.chromium.launch(executable_path="/usr/bin/google-chrome", args=["--no-sandbox"])
    page = b.new_page(viewport={"width": 1400, "height": 1000})
    page.on("console", lambda m: errors.append(m.text) if m.type == "error" else None)
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.goto(base + "/")
    page.wait_for_selector("text=Data file")
    page.set_input_files("input[type=file]", data_file)
    page.wait_for_selector("text=Parameters", timeout=60000)
    page.wait_for_timeout(800)
    page.click("button:has-text('Analyze')")
    page.wait_for_selector("text=Readings analysed", timeout=120000)
    page.wait_for_timeout(800)
    tiles = page.inner_text(".tiles")
    print("tiles:", " | ".join(tiles.split("\n")[:8]))
    page.screenshot(path=f"{shots}/1_analysis.png", full_page=False)
    page.locator("app-series-chart canvas").scroll_into_view_if_needed()
    page.screenshot(path=f"{shots}/2_chart.png", full_page=False)
    page.fill(".ask input", "When was it most often above its normal range?")
    page.click(".ask button")
    page.wait_for_selector(".answer pre", timeout=60000)
    print("answer:", page.inner_text(".answer pre")[:200].replace("\n", " / "))
    page.locator("app-data-table").scroll_into_view_if_needed()
    rows = page.locator("app-data-table tbody tr").count()
    print("listing rows on page 1:", rows)
    page.screenshot(path=f"{shots}/3_listing.png", full_page=False)
    page.click("nav >> text=About")
    page.wait_for_selector("text=About this installation")
    page.screenshot(path=f"{shots}/4_about.png")
    page.click("nav >> text=History")
    page.wait_for_selector("text=Report history")
    page.goto(base + "/classic")
    page.wait_for_load_state("networkidle")
    print("classic title:", page.title())
    page.screenshot(path=f"{shots}/5_classic.png")
    b.close()
real = [e for e in errors if "501" not in e and "Not Implemented" not in e]
print("console errors:", real or "none")
sys.exit(1 if real else 0)
