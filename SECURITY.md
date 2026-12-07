# Política de Seguridad (Security Policy)

## Reporte de Vulnerabilidades

La seguridad de red y la prevención de fugas de IP/DNS son el propósito central de **IPLeak Desktop Guard**. Si descubres cualquier condición de carrera (*race condition*), vector de fuga de tráfico durante la transición del Kill Switch o problema en el manejo de reglas del Firewall de Windows:

1. Abre un reporte detallado en la pestaña **Issues / Security Advisories** del repositorio describiendo:
   - Versión de Windows (`winver` / Build).
   - Cliente y protocolo VPN utilizado (ej. Proton VPN WireGuard / `ProTUN`, OpenVPN).
   - Pasos exactos para reproducir la condición de fuga.
2. No incluyas direcciones IP residenciales reales ni tokens privados en capturas o registros públicos.

## Garantías de Privacidad y Cero Telemetría

- **Cero telemetría o recolección de datos**: Esta aplicación no envía ningún dato a servidores propios ni de terceros más allá de las consultas públicas de verificación de fugas (`ipleak.net`, `edns.ip-api.com`, `bash.ws` y servidores públicos UDP STUN `cloudflare`/`google`).
- **Reversibilidad total del Firewall**: Todas las reglas creadas llevan el prefijo `IPLeakGuard_Block_` o `IPLeakGuard_AgyOnly_` y se eliminan íntegramente al desbloquear o salir de la aplicación.
