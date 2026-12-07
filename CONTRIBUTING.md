# Guía de Contribución (Contributing)

¡Las contribuciones de ingenieros de redes, seguridad y desarrolladores Windows son bienvenidas!

## Principios Técnicos del Proyecto
Para mantener la identidad ultraligera del proyecto, todo Pull Request debe respetar estas tres reglas de ingeniería:
1. **Cero dependencias pesadas / Cero paquetes NuGet externos**: El proyecto debe seguir compilando en menos de 3 segundos usando únicamente el compilador nativo de Windows (`csc.exe`) ejecutando `.\build.ps1`.
2. **Huella mínima de recursos**: Ningún temporizador debe realizar *polling* HTTP agresivo en reposo ni consumir CPU medible en espera (`0.0% CPU` en reposo).
3. **Fail-Safe de Red**: Toda regla inyectada en Windows Defender Firewall debe pertenecer a los grupos `IPLeakGuard_KillSwitch` o `IPLeakGuard_AntigravityGuard` y limpiarse sin dejar residuos al cerrar la aplicación.

## Flujo de Trabajo
1. Haz un **Fork** del repositorio.
2. Crea una rama descriptiva (`git checkout -b feat/soporte-mullvad-tun`).
3. Compila y ejecuta la autoprueba local:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   .\dist\IPLeakWidget.exe --self-test
   ```
4. Envía tu **Pull Request** detallando las pruebas realizadas.
