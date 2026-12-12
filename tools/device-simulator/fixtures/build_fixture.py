#!/usr/bin/env python3
"""Builds uci-appliances-2016-01-12.csv from the UCI Appliances Energy Prediction dataset.

Source:  https://archive.ics.uci.edu/dataset/374/appliances+energy+prediction
License: CC BY 4.0. Luis Candanedo, 2017, https://doi.org/10.24432/C5VC8G

Downloads the archive, verifies its checksum, and keeps two days and four columns. Values
are copied, not cleaned or converted; unit conversion happens in the simulator.

Usage: python build_fixture.py
"""
import csv
import hashlib
import io
import urllib.request
import zipfile
from pathlib import Path

URL = "https://archive.ics.uci.edu/static/public/374/appliances+energy+prediction.zip"
CSV_SHA256 = "2820bf712ad0275cb18b85a05250926100d8e65ebb9f4d2d016ca91ea152a25d"
DAYS = ("2016-01-12", "2016-01-13")
OUTPUT = Path(__file__).with_name("uci-appliances-2016-01-12.csv")


def main() -> None:
    with urllib.request.urlopen(URL, timeout=120) as response:
        archive = zipfile.ZipFile(io.BytesIO(response.read()))
    raw = archive.read("energydata_complete.csv")
    if hashlib.sha256(raw).hexdigest() != CSV_SHA256:
        raise SystemExit("The source file changed: review it before updating the checksum.")

    with OUTPUT.open("w", encoding="utf-8", newline="") as file:
        writer = csv.writer(file, lineterminator="\n")
        writer.writerow(["source_row", "source_time", "appliances_wh", "kitchen_c", "kitchen_rh_pct"])
        kept = 0
        for number, row in enumerate(csv.DictReader(io.StringIO(raw.decode("utf-8"))), start=1):
            if row["date"].startswith(DAYS):
                writer.writerow([number, row["date"], int(row["Appliances"]), round(float(row["T1"]), 2), round(float(row["RH_1"]), 2)])
                kept += 1
    print(f"{kept} rows -> {OUTPUT.name}")


if __name__ == "__main__":
    main()
