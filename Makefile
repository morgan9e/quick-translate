VERSION := $(shell python -c "import json; print(json.load(open('browser/manifest.json'))['version'])")
XPI := dist/quick-translate-$(VERSION).xpi
EXE := dist/QuickTranslate.exe

.PHONY: all browser windows clean

all: browser windows

browser: $(XPI)

windows: $(EXE)

$(XPI): $(wildcard browser/*.* browser/icons/*)
	python -c "import os, zipfile, pathlib; r = pathlib.Path('browser'); os.makedirs('dist', exist_ok=True); z = zipfile.ZipFile('$@', 'w', zipfile.ZIP_DEFLATED); [z.write(f, f.relative_to(r).as_posix()) for f in sorted(r.rglob('*')) if f.is_file()]; z.close()"
	@echo Built $@

$(EXE): windows/QuickTranslate.cs windows/icon-light.ico windows/icon-dark.ico windows/build.ps1
	powershell -NoProfile -ExecutionPolicy Bypass -File windows/build.ps1

clean:
	python -c "import shutil; shutil.rmtree('dist', ignore_errors=True)"
