from pathlib import Path
from shutil import copy2

from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches, Pt, RGBColor


NAVY = "172A3A"
GOLD = "B58A3A"
SLATE = "4B5963"
LIGHT = "E7ECEF"


def shade_paragraph(paragraph, fill):
    p_pr = paragraph._p.get_or_add_pPr()
    shade = OxmlElement("w:shd")
    shade.set(qn("w:fill"), fill)
    p_pr.append(shade)


def bottom_border(paragraph, color=GOLD, size="16"):
    p_pr = paragraph._p.get_or_add_pPr()
    borders = OxmlElement("w:pBdr")
    border = OxmlElement("w:bottom")
    border.set(qn("w:val"), "single")
    border.set(qn("w:sz"), size)
    border.set(qn("w:space"), "6")
    border.set(qn("w:color"), color)
    borders.append(border)
    p_pr.append(borders)


def add_control(paragraph, title, placeholder, tag=None, bold=False, color=NAVY):
    sdt = OxmlElement("w:sdt")
    props = OxmlElement("w:sdtPr")
    alias = OxmlElement("w:alias")
    alias.set(qn("w:val"), title)
    props.append(alias)
    tag_node = OxmlElement("w:tag")
    tag_node.set(qn("w:val"), tag or title)
    props.append(tag_node)
    text_type = OxmlElement("w:text")
    props.append(text_type)
    sdt.append(props)

    content = OxmlElement("w:sdtContent")
    run = OxmlElement("w:r")
    run_props = OxmlElement("w:rPr")
    if bold:
        run_props.append(OxmlElement("w:b"))
    run_color = OxmlElement("w:color")
    run_color.set(qn("w:val"), color)
    run_props.append(run_color)
    run.append(run_props)
    text = OxmlElement("w:t")
    text.set(qn("xml:space"), "preserve")
    text.text = placeholder
    run.append(text)
    content.append(run)
    sdt.append(content)
    paragraph._p.append(sdt)


def set_cell_free_document_defaults(document):
    styles = document.styles
    normal = styles["Normal"]
    normal.font.name = "Aptos"
    normal.font.size = Pt(8.8)
    normal.font.color.rgb = RGBColor.from_string(SLATE)
    normal.paragraph_format.space_after = Pt(2.5)
    normal.paragraph_format.line_spacing = 1.0

    for name, size in (("Title", 18.5), ("Heading 1", 10.5), ("Heading 2", 9.5)):
        style = styles[name]
        style.font.name = "Aptos Display"
        style.font.size = Pt(size)
        style.font.bold = True
        style.font.color.rgb = RGBColor.from_string(NAVY)
        style.paragraph_format.keep_with_next = True
        style.paragraph_format.space_before = Pt(5)
        style.paragraph_format.space_after = Pt(2)


def add_heading(document, number, text):
    paragraph = document.add_paragraph(style="Heading 1")
    paragraph.add_run(f"{number}  {text}")
    bottom_border(paragraph, LIGHT, "6")
    return paragraph


def add_label(paragraph, label):
    run = paragraph.add_run(label)
    run.bold = True
    run.font.color.rgb = RGBColor.from_string(NAVY)


def add_page_field(paragraph):
    run = paragraph.add_run()
    fld_char = OxmlElement("w:fldChar")
    fld_char.set(qn("w:fldCharType"), "begin")
    instr = OxmlElement("w:instrText")
    instr.set(qn("xml:space"), "preserve")
    instr.text = " PAGE "
    separate = OxmlElement("w:fldChar")
    separate.set(qn("w:fldCharType"), "separate")
    value = OxmlElement("w:t")
    value.text = "1"
    end = OxmlElement("w:fldChar")
    end.set(qn("w:fldCharType"), "end")
    for node in (fld_char, instr, separate, value, end):
        run._r.append(node)


def build_template(output_path):
    output_path.parent.mkdir(parents=True, exist_ok=True)
    document = Document()
    set_cell_free_document_defaults(document)
    section = document.sections[0]
    section.top_margin = Inches(0.42)
    section.bottom_margin = Inches(0.42)
    section.left_margin = Inches(0.62)
    section.right_margin = Inches(0.62)

    header = section.header.paragraphs[0]
    header.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    mark = header.add_run("NOON ARCHITECTURAL ENGINEERING")
    mark.bold = True
    mark.font.size = Pt(8.5)
    mark.font.color.rgb = RGBColor.from_string(NAVY)
    bottom_border(header, GOLD, "12")

    title = document.add_paragraph(style="Title")
    title.alignment = WD_ALIGN_PARAGRAPH.CENTER
    title.add_run("ARCHITECTURAL DESIGN SERVICES AGREEMENT")
    subtitle = document.add_paragraph()
    subtitle.alignment = WD_ALIGN_PARAGRAPH.CENTER
    subtitle_run = subtitle.add_run("A concise professional-services agreement generated from an approved project intake")
    subtitle_run.italic = True
    subtitle_run.font.size = Pt(8.5)
    subtitle_run.font.color.rgb = RGBColor.from_string(SLATE)

    reference = document.add_paragraph()
    reference.alignment = WD_ALIGN_PARAGRAPH.CENTER
    shade_paragraph(reference, "F4F6F7")
    add_label(reference, "Contract / Project Reference: ")
    add_control(reference, "Contract Number / Project Code", "[Contract Number / Project Code]", bold=True)
    reference.add_run("     ")
    add_label(reference, "Date: ")
    add_control(reference, "Contract Date", "[Contract Date]", "Type=Date; Auto=Today", bold=True)

    intro = document.add_paragraph()
    intro.add_run("This Architectural Design Services Agreement (the “Agreement”) is entered into on the date stated above between the following parties for the project described below.")

    add_heading(document, "1.", "THE PARTIES")
    first = document.add_paragraph()
    add_label(first, "First Party — Consultant. ")
    first.add_run("Noon Architectural Engineering, acting through its duly authorized representative (the “Consultant”).")

    second = document.add_paragraph()
    add_label(second, "Second Party — Client. ")
    add_control(second, "Client Name", "[Client Name]", bold=True)
    second.add_run(" (the “Client”). Notices may be sent to ")
    add_control(second, "Contact Email", "[Contact Email]", "Validate=Email", bold=True)
    second.add_run("; telephone: ")
    add_control(second, "Contact Phone", "[Contact Phone]", "Required=No")
    second.add_run(".")

    add_heading(document, "2.", "PROJECT")
    project = document.add_paragraph()
    project.add_run("The Client appoints the Consultant for a ")
    add_control(project, "Project Type", "[Project Type]", bold=True)
    project.add_run(" located at ")
    add_control(project, "Project Location", "[Project Location]", bold=True)
    project.add_run(". The recorded land area is ")
    add_control(project, "Land Area", "[Land Area]", "Type=Number; Format=Thousands; Decimals=2", bold=True)
    project.add_run(" m².")

    floors = document.add_paragraph()
    add_label(floors, "Recorded building components: ")
    floors.add_run("basement floors ")
    add_control(floors, "Basement Floors", "[Basement Floors]", "Type=Number; Decimals=0")
    floors.add_run("; ground floors ")
    add_control(floors, "Ground Floors", "[Ground Floors]", "Type=Number; Decimals=0")
    floors.add_run("; non-typical floors ")
    add_control(floors, "Non-Typical Floors", "[Non-Typical Floors]", "Type=Number; Decimals=0")
    floors.add_run("; typical floors ")
    add_control(floors, "Typical Floors", "[Typical Floors]", "Type=Number; Decimals=0")
    floors.add_run(".")

    add_heading(document, "3.", "SERVICES AND PROGRAM")
    services = document.add_paragraph()
    add_label(services, "Services. ")
    services.add_run("The Consultant will provide: ")
    add_control(services, "Services", "[Services]", bold=True)
    services.add_run(". Deliverables will be prepared with reasonable professional skill and care using the project information approved by the Client.")

    duration = document.add_paragraph()
    add_label(duration, "Program. ")
    duration.add_run("The planned service duration is ")
    add_control(duration, "Contract Duration", "[Contract Duration]", bold=True)
    duration.add_run(", beginning after the Agreement is accepted and the Consultant receives the information, access, and decisions reasonably required to proceed. Authority or third-party review periods are excluded unless stated otherwise in writing.")

    add_heading(document, "4.", "FEES AND VAT")
    fee = document.add_paragraph()
    fee.add_run("The professional fee before VAT is ")
    add_control(fee, "Price", "[Price]", bold=True)
    fee.add_run(". VAT is ")
    add_control(fee, "VAT Amount", "[VAT Amount]", bold=True)
    fee.add_run(", making the total contract value ")
    add_control(fee, "Contract Total", "[Contract Total]", bold=True, color=GOLD)
    fee.add_run(". The Client will pay invoices according to the agreed billing schedule. Government, authority, printing, survey, specialist-consultant, and similar third-party fees are excluded unless expressly included in the Services.")

    add_heading(document, "5.", "CLIENT INFORMATION, CHANGES, AND USE")
    obligations = document.add_paragraph(style=None)
    obligations.add_run("The Client will provide complete and accurate ownership documents, surveys, requirements, approvals, and timely decisions. A material change to the approved brief, site information, Services, or deliverables is a variation and may require an adjusted fee and program confirmed in writing. Drawings remain subject to professional coordination, applicable authority review, and written approval before construction or statutory use.")

    add_heading(document, "6.", "ACCEPTANCE")
    acceptance = document.add_paragraph()
    acceptance.add_run("This Agreement records the complete short-form understanding for the Services stated above and may be amended only in writing by both parties. A company authorization stamp confirms issuance by the Consultant; it does not represent the Client’s signature or acceptance. The Agreement becomes effective when accepted by both parties, including by an approved electronic-signature method.")

    signatures = document.add_paragraph()
    signatures.paragraph_format.space_before = Pt(6)
    add_label(signatures, "FIRST PARTY — CONSULTANT\n")
    signatures.add_run("Noon Architectural Engineering  |  Authorized signatory: ____________________\nSignature / stamp: ________________________________   Date: __________________")

    client_signature = document.add_paragraph()
    client_signature.paragraph_format.space_before = Pt(5)
    add_label(client_signature, "SECOND PARTY — CLIENT\n")
    client_signature.add_run("Client identified in Section 1  |  Authorized signatory: ____________________\nSignature: ________________________________________   Date: __________________")

    footer = section.footer.paragraphs[0]
    footer.alignment = WD_ALIGN_PARAGRAPH.CENTER
    footer_run = footer.add_run("NoonArch Office Hub agreement  •  Controlled project record  •  Page ")
    footer_run.font.size = Pt(7.5)
    footer_run.font.color.rgb = RGBColor.from_string(SLATE)
    add_page_field(footer)

    document.core_properties.title = "Architectural Design Services Agreement"
    document.core_properties.subject = "NoonArch Office Hub professional short-form contract template"
    document.core_properties.author = "Noon Architectural Engineering"
    document.core_properties.comments = "Static legal text with NoonArch Office Hub/Contracts content controls."
    document.save(output_path)


def main():
    root = Path(__file__).resolve().parents[1]
    internal = root / "src" / "OfficePilot.Api" / "sample-data" / "templates" / "R_OfficePilot_V4.docx"
    external = Path(r"D:\Folder accessed by AI\GPT\Contracts\Template\R_OfficePilot_V4.docx")
    build_template(internal)
    copy2(internal, external)
    print(internal)
    print(external)


if __name__ == "__main__":
    main()
