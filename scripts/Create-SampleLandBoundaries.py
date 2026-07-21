from pathlib import Path
from shutil import copy2

from reportlab.lib.colors import HexColor
from reportlab.lib.pagesizes import A4, landscape
from reportlab.pdfgen import canvas


def build(path: Path):
    path.parent.mkdir(parents=True, exist_ok=True)
    width, height = landscape(A4)
    pdf = canvas.Canvas(str(path), pagesize=(width, height), pageCompression=1)
    navy, gold, slate, light = map(HexColor, ("#172A3A", "#B58A3A", "#4B5963", "#E7ECEF"))

    pdf.setFillColor(navy)
    pdf.rect(0, height - 76, width, 76, stroke=0, fill=1)
    pdf.setFillColorRGB(1, 1, 1)
    pdf.setFont("Helvetica-Bold", 20)
    pdf.drawString(42, height - 44, "SAMPLE LAND BOUNDARIES")
    pdf.setFont("Helvetica", 9)
    pdf.drawRightString(width - 42, height - 42, "NOONARCH OFFICE HUB · JUDGE DEMO")
    pdf.setFillColor(slate)
    pdf.setFont("Helvetica", 8)
    pdf.drawString(42, height - 95, "Synthetic survey-style fixture created for demonstration. Not for permit or construction use.")

    points_m = [(0, 0), (36, 0), (43, 18), (31, 36), (7, 32), (-5, 15)]
    scale, origin_x, origin_y = 8.4, 255, 145
    points = [(origin_x + x * scale, origin_y + y * scale) for x, y in points_m]
    pdf.setStrokeColor(light)
    pdf.setLineWidth(0.4)
    for x in range(80, int(width - 70), 24):
        pdf.line(x, 85, x, height - 125)
    for y in range(85, int(height - 120), 24):
        pdf.line(80, y, width - 70, y)

    pdf.setStrokeColor(navy)
    pdf.setLineWidth(3)
    boundary = pdf.beginPath()
    boundary.moveTo(*points[0])
    for point in points[1:]:
        boundary.lineTo(*point)
    boundary.close()
    pdf.drawPath(boundary, stroke=1, fill=0)

    distances = ["36.00 m", "19.31 m", "21.63 m", "24.33 m", "20.81 m", "15.81 m"]
    bearings = ["90°00'00\"", "21°15'02\"", "326°18'36\"", "260°32'16\"", "215°13'03\"", "161°33'54\""]
    offsets = [(0, -18), (16, 0), (16, 0), (0, 14), (-26, 0), (-30, 0)]
    pdf.setFillColor(navy)
    for index, ((x1, y1), (x2, y2)) in enumerate(zip(points, points[1:] + points[:1])):
        mx, my = (x1 + x2) / 2 + offsets[index][0], (y1 + y2) / 2 + offsets[index][1]
        pdf.setFont("Helvetica-Bold", 8)
        pdf.drawCentredString(mx, my + 5, distances[index])
        pdf.setFont("Helvetica", 7)
        pdf.drawCentredString(mx, my - 5, bearings[index])

    for index, (x, y) in enumerate(points, start=1):
        pdf.setFillColor(gold)
        pdf.circle(x, y, 5, stroke=0, fill=1)
        pdf.setFillColor(navy)
        pdf.setFont("Helvetica-Bold", 7)
        pdf.drawString(x + 7, y + 4, f"P{index}")

    pdf.setFillColor(navy)
    pdf.setFont("Helvetica-Bold", 10)
    pdf.drawString(42, 62, "CONTROLLED SAMPLE")
    pdf.setFillColor(slate)
    pdf.setFont("Helvetica", 8)
    pdf.drawString(42, 48, "Six closed boundary segments · dimensions and bearings intentionally shown for CAD reasoning")
    pdf.drawRightString(width - 42, 48, "Drawing ref: OP-SAMPLE-001")
    pdf.save()
    manifest = ";".join(f"{x},{y}" for x, y in points_m)
    with path.open("ab") as stream:
        stream.write(f"\n%OfficePilotBoundaryMeters={manifest}\n".encode("ascii"))


def main():
    root = Path(__file__).resolve().parents[1]
    frontend = root / "frontend" / "public" / "sample-data" / "Land Boundaries.pdf"
    backend = root / "src" / "OfficePilot.Api" / "sample-data" / "Land Boundaries.pdf"
    build(frontend)
    backend.parent.mkdir(parents=True, exist_ok=True)
    copy2(frontend, backend)
    print(frontend)
    print(backend)


if __name__ == "__main__":
    main()
