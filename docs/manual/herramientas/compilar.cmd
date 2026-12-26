@echo off
rem Regenera las capturas numeradas desde img\anotaciones.json y compila el manual (latexmk hace todas las pasadas).
setlocal
cd /d "%~dp0.."
python -I herramientas\generar_anotaciones.py || goto :error
latexmk -xelatex -interaction=nonstopmode -halt-on-error manual-usuario.tex || goto :error
echo.
echo Listo: %CD%\manual-usuario.pdf
exit /b 0
:error
echo Fallo la generacion o la compilacion. Revisa build\manual-usuario.log
exit /b 1
