"""Rebuild the embedded layout from the reference, retaining no sample season data.

Uses only ZIP/XML operations to preserve styles, widths, heights, merges and views.
Run from the repository root. Does not modify the reference workbook.
"""
from io import BytesIO
from pathlib import Path
import xml.etree.ElementTree as ET
from zipfile import ZipFile, ZIP_DEFLATED

NS = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'
ET.register_namespace('', NS)
def tag(name):
    return '{' + NS + '}' + name

source = Path('reference-docs/Bowl-Template-2026.xlsx')
target = Path('src/AgainstTheSpread.Core/Resources/BowlPicksLayout.xlsx')
labels = {'C3': 'Name:', 'C5': 'Favorite', 'F5': 'Underdog',
          'G5': 'Winner Against the Spread', 'H5': 'Confidence Points',
          'I5': 'Outright Winner', 'C47': '*  Add name here'}
with ZipFile(source) as original, ZipFile(target, 'w', ZIP_DEFLATED) as output:
    removed = {'xl/sharedStrings.xml', 'xl/calcChain.xml',
               'xl/worksheets/_rels/sheet1.xml.rels'}
    for entry in original.namelist():
        if entry in removed or entry.startswith(('xl/drawings/', 'xl/persons/', 'xl/printerSettings/')):
            continue
        data = original.read(entry)
        if entry == 'xl/worksheets/sheet1.xml':
            # ElementTree drops unused xmlns declarations, but mc:Ignorable
            # contains prefix names as text. Keep those names bound, including
            # namespaces whose extension elements are removed below.
            namespaces = dict(value for _, value in ET.iterparse(BytesIO(data), events=('start-ns',)))
            for prefix, uri in namespaces.items():
                ET.register_namespace(prefix, uri)
            root = ET.fromstring(data)
            for cell in root.iter(tag('c')):
                for child in list(cell):
                    cell.remove(child)
                cell.attrib.pop('t', None)
                if cell.get('r') in labels:
                    cell.set('t', 'inlineStr')
                    ET.SubElement(ET.SubElement(cell, tag('is')), tag('t')).text = labels[cell.get('r')]
            for child in list(root):
                if child.tag in (tag('drawing'), tag('extLst')):
                    root.remove(child)
                if child.tag == tag('pageSetup'):
                    for key in list(child.attrib):
                        if key.endswith('}id'):
                            del child.attrib[key]
            used_namespaces = {name[1:].split('}')[0]
                               for element in root.iter()
                               for name in (element.tag, *element.attrib)
                               if name.startswith('{')}
            ignorable = root.get('{http://schemas.openxmlformats.org/markup-compatibility/2006}Ignorable', '')
            for prefix in ignorable.split():
                uri = namespaces[prefix]
                if uri not in used_namespaces:
                    root.set('xmlns:' + prefix, uri)
            data = ET.tostring(root, encoding='utf-8', xml_declaration=True)
        elif entry == 'xl/workbook.xml':
            root = ET.fromstring(data)
            for child in list(root):
                if child.tag not in {tag('bookViews'), tag('sheets'), tag('calcPr')}:
                    root.remove(child)
            root.attrib.clear()
            for el in root.iter():
                for key in list(el.attrib):
                    if key.startswith('{') and not key.startswith('{http://schemas.openxmlformats.org/officeDocument/2006/relationships}'):
                        del el.attrib[key]
            data = ET.tostring(root, encoding='utf-8', xml_declaration=True)
        elif entry in ('[Content_Types].xml', 'xl/_rels/workbook.xml.rels'):
            root = ET.fromstring(data)
            for child in list(root):
                text = ' '.join(child.attrib.values())
                if any(word in text for word in ('sharedStrings', 'calcChain', 'drawing', 'person', 'printerSettings')):
                    root.remove(child)
            data = ET.tostring(root, encoding='utf-8', xml_declaration=True)
        elif entry == 'docProps/core.xml':
            data = b'<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties"/>'
        output.writestr(entry, data)
print(target)
