"""Builds Assets/OpenSkylines/Resources/Data/tides_eot20.bytes from EOT20.

EOT20 (Hart-Davis et al. 2021, DGFI-TUM, CC BY 4.0, doi:10.17882/79489) is a
global ocean tide model on a 0.125 degree grid. The game only needs the tide
along coasts, so this keeps the ocean cells next to land, every other cell
(0.25 degree), with the five main constituents (M2, S2, N2, K1, O1).

Usage: python build_tide_table.py <folder with *_ocean_eot20.nc> <output .bytes>
Needs numpy and netCDF4.

Format (deflate-compressed, little-endian):
  "OSTD" uint32 version=1 uint32 count
  per point: int16 lat*100, int16 lon*100 (-180..180),
             5 x (uint16 amplitude mm, uint16 phase*100 degrees)  in order M2 S2 N2 K1 O1
"""
import struct, sys, zlib
import numpy as np
import netCDF4

CONSTITUENTS = ["M2", "S2", "N2", "K1", "O1"]

def main(folder, output):
    amp, pha = {}, {}
    for c in CONSTITUENTS:
        d = netCDF4.Dataset(f"{folder}/{c}_ocean_eot20.nc")
        a = np.ma.filled(d["amplitude"][:], np.nan)
        p = np.ma.filled(d["phase"][:], np.nan)
        amp[c], pha[c] = a, p
        lat, lon = d["lat"][:], d["lon"][:]
    # Ocean: every constituent known. A cell with M2 but a gap in another one
    # would write NaN, which int(round()) cannot take (issue #524).
    ocean = np.ones(amp["M2"].shape, dtype=bool)
    for c in CONSTITUENTS:
        ocean &= np.isfinite(amp[c]) & np.isfinite(pha[c])
    land = ~ocean
    # An ocean cell is coastal when land is within two cells. Longitude wraps
    # round the globe; latitude does not, so the grid is padded with sea there
    # (np.roll alone would put the Antarctic rows next to the Arctic ones).
    padded = np.pad(land, ((2, 2), (0, 0)), constant_values=False)
    near_land = np.zeros_like(land)
    for di in range(-2, 3):
        rows = padded[2 + di:2 + di + land.shape[0], :]
        for dj in range(-2, 3):
            near_land |= np.roll(rows, dj, axis=1)
    coastal = ocean & near_land
    coastal[1::2, :] = False
    coastal[:, 1::2] = False
    ii, jj = np.nonzero(coastal)
    out = bytearray(b"OSTD") + struct.pack("<II", 1, len(ii))
    for i, j in zip(ii, jj):
        lo = ((lon[j] + 180.0) % 360.0) - 180.0
        out += struct.pack("<hh", int(round(lat[i] * 100)), int(round(lo * 100)))
        for c in CONSTITUENTS:
            a_mm = int(round(min(amp[c][i, j] * 10.0, 65535)))  # cm -> mm
            p = int(round((pha[c][i, j] % 360.0) * 100)) % 36000
            out += struct.pack("<HH", a_mm, p)
    data = zlib.compress(bytes(out), 9)[2:-4]  # raw deflate
    open(output, "wb").write(data)
    print(f"{len(ii)} coastal points, {len(data)} bytes")

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
