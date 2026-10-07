from pathlib import Path

root = Path(r'E:\Visualstudio\WENAudioBus\Driver')
text_ext = {'.cpp', '.h', '.vcxproj', '.filters', '.rc', '.inx', '.inf', '.sln', '.slnx', '.props'}
repls = {
    'TabletAudioSample': 'WENAudioBus',
    'tabletaudiosample': 'wenaudiobus',
    'ComponentizedAudioSample': 'WENAudioBus',
    'componentizedaudiosample': 'wenaudiobus',
    'SYSVAD_ComponentizedAudioSample': 'WENAudioBus',
    'sysvad_ComponentizedAudioSample': 'WENAudioBus',
    'Virtual Audio Device (WDM) - Tablet Sample': 'WEN AUDIO BUS',
    'Virtual Audio Device (WDM) - Tablet Sample Driver': 'WEN AUDIO BUS Driver',
    'SYSVAD_SA.DeviceDesc': 'WENAudioBus.DeviceDesc',
}
for p in root.rglob('*'):
    if p.is_file() and p.suffix.lower() in text_ext and 'x64' not in p.parts and 'obj' not in p.parts:
        try:
            s = p.read_text(encoding='utf-8-sig')
        except UnicodeDecodeError:
            continue
        old = s
        for a, b in repls.items():
            s = s.replace(a, b)
        if s != old:
            p.write_text(s, encoding='utf-8')

# Keep only one render endpoint in the copied Tablet/WEN mini-pair table.
p = root / 'WENAudioBus' / 'minipairs.h'
if not p.exists():
    p = root / 'TabletAudioSample' / 'minipairs.h'
s = p.read_text(encoding='utf-8-sig')
start = s.find('static\nPENDPOINT_MINIPAIR  g_RenderEndpoints[]')
if start >= 0:
    end = s.find('#define g_cRenderEndpoints', start)
    block = '''static\nPENDPOINT_MINIPAIR g_RenderEndpoints[] =\n{\n    &SpeakerMiniports,\n};\n\n'''
    s = s[:start] + block + s[end:]
start = s.find('static\nPENDPOINT_MINIPAIR  g_CaptureEndpoints[]')
if start >= 0:
    end = s.find('#define g_cCaptureEndpoints', start)
    block = '''static\nPENDPOINT_MINIPAIR g_CaptureEndpoints[] =\n{\n    nullptr,\n};\n\n'''
    s = s[:start] + block + s[end:]
    s = s.replace('#define g_cCaptureEndpoints (SIZEOF_ARRAY(g_CaptureEndpoints))', '#define g_cCaptureEndpoints 0')
p.write_text(s, encoding='utf-8')

# Disable optional endpoint families in the copied driver project.
proj = root / 'WENAudioBus' / 'WENAudioBus.vcxproj'
if not proj.exists():
    proj = root / 'TabletAudioSample' / 'WENAudioBus.vcxproj'
if proj.exists():
    s = proj.read_text(encoding='utf-8-sig')
    s = s.replace(';SYSVAD_BTH_BYPASS;SYSVAD_USB_SIDEBAND', '')
    proj.write_text(s, encoding='utf-8')
print('Branding and render-only minimization completed.')
