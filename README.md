<div align="center">

# 🛡️ IPLeak Desktop Guard & Dual Kill Switch

**Monitor nativo ultraligero de fugas IP / IPv6 / WebRTC STUN / DNS para Windows con Doble Kill Switch por Firewall, Sirena de Emergencia PCM y Bloqueo Selectivo de IDE por Geolocalización.**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0078D4?style=for-the-badge&logo=windows)](https://github.com/karma4eh/ipleak-desktop-guard)
[![Language](https://img.shields.io/badge/C%23-Native%20Win32%20%2F%20.NET-239120?style=for-the-badge&logo=csharp)](./src)
[![Binary Size](https://img.shields.io/badge/Binary-~118%20KB%20Standalone-22C55E?style=for-the-badge)](./build.ps1)
[![Idle CPU](https://img.shields.io/badge/Idle%20CPU-0.0%25-38BDF8?style=for-the-badge)](./docs/ARCHITECTURE.md)
[![License: MIT](https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge)](./LICENSE)

<br/>

![Vista previa de los 3 estados de IPLeak Desktop Guard](assets/widget-preview.svg)

</div>

---

## 🎯 ¿Para qué sirve y qué problema de ingeniería resuelve?

Abrir constantemente `https://ipleak.net/` en una pestaña del navegador consume memoria, depende de revisión manual y **no puede reaccionar a tiempo** cuando un túnel VPN cae por microcortes o cambia silenciosamente de ruta.

**IPLeak Desktop Guard** lleva todos los motores técnicos de **IPLeak.net** directamente al escritorio de Windows como un **widget nativo permanente de ~118 KB** (sin Electron, sin Chromium, sin WebView2) y le añade una capa activa de **defensa de red *Fail-Closed***:

1. **Auditoría continua idéntica a IPLeak.net**: Verifica en paralelo tu **IPv4 pública (ISP, ASN, País, Ciudad, Tor)**, exposición **IPv6**, fugas reales **UDP STUN / WebRTC (`RFC 5389`)** y **21 sondas de entropía DNS** contra servidores autoritativos independientes.
2. **Doble Kill Switch Independiente (compatible con Proton VPN `ProTUN` / WireGuard / OpenVPN)**: Si tu túnel VPN cae o tu IP cambia fuera de **Estados Unidos (`US`)**, bloquea en **milisegundos** la salida a internet de todos los navegadores y procesos activos en el **Firewall de Windows**, dejando en lista blanca exclusivamente a los servicios de **Proton VPN** para que pueda reconectarse sin interbloqueos (*deadlock*) y levantando el bloqueo solo cuando confirma que la nueva conexión en EE.UU. es **100% segura y sin fugas**.
3. **Modo Dual con Bloqueo Selectivo de Antigravity IDE (`🌐 Mi IP Local`)**: ¿Quieres desconectar tu VPN para navegar, ver streaming o jugar con baja latencia usando tu propia IP local sin exponer tu entorno de desarrollo? Con **1 clic**, el widget libera todo tu internet normal mientras **sella a 0 bytes en el Firewall e impide abrir Antigravity IDE** hasta que vuelvas a conectarte a una VPN de EE.UU.
4. **Sirena Acústica Real de Emergencia**: Sintetiza digitalmente en memoria RAM una alarma de emergencia PCM armónica en bucle para alertarte al instante ante cualquier caída de túnel, con silenciamiento de 1 clic que mantiene el bloqueo de red activo.

---

## ⚡ Comparativa de Consumo de Recursos

| Métrica | Pestaña Navegador / App Electron | **IPLeak Desktop Guard (C# Nativo)** |
| :--- | :---: | :---: |
| **Tamaño del ejecutable** | `140 MB – 280 MB` | **`~118 KB` (Ejecutable único sin DLLs externas)** |
| **Consumo de CPU en reposo** | `0.8% – 4.5%` | **`0.00%` (Guiado por eventos del SO)** |
| **Memoria RAM privada** | `180 MB – 420 MB` | **`~25 MB – 31 MB`** |
| **Tiempo de reacción ante caída de túnel** | Manual (al recargar página) | **`< 50 ms` (`NetworkChange` + Watchdog local 1s)** |
| **Dependencias externas / Instaladores** | Node / Chromium Runtime | **Ninguna (Compila con `csc.exe` integrado en Windows)** |

---

## 🧠 Arquitectura del Sistema y Flujo de Protección

```mermaid
flowchart TD
    subgraph OS["Subsistema de Red y Kernel de Windows 10/11"]
        NIC["Eventos NetworkChange + Adaptador ProTUN (1s, 0 Tráfico)"]
        WFP["Windows Defender Firewall COM (HNetCfg.FwPolicy2)"]
        PROC["Win32 Process Inspector (QueryFullProcessImageName)"]
    end

    subgraph ENGINES["Motores de Verificación IPLeak (src/LeakScanner.cs)"]
        V4["IPv4 & Geo/ASN API (ipv4.ipleak.net)"]
        V6["IPv6 Leak Probe (ipv6.ipleak.net)"]
        STUN["RFC 5389 Binary UDP STUN (20-byte XOR-MAPPED-ADDRESS)"]
        DNS["21 Sondas Aleatorias DNS (ipleak.net + edns.ip-api + bash.ws)"]
    end

    subgraph MODES["Máquina de Estados Dual (src/WidgetForm.cs)"]
        M1["🛡 Modo 1: VPN USA (Kill Switch Global)"]
        M2["🌐 Modo 2: Mi IP Local (Solo Bloquear Antigravity IDE)"]
    end

    NIC --> MODES
    ENGINES --> MODES

    M1 -- "Túnel cae o IP != US" --> LOCK["🔒 Bloqueo Firewall de Todos los Procesos (Whitelist: Proton VPN)"]
    LOCK --> SIREN["🚨 Sirena PCM 44.1kHz + Panel Rojo TopMost"]
    LOCK -- "Sondeo cada 4s confirma ProTUN + US + 0 Fugas" --> UNLOCK["✔ Restauración Automática Segura"]

    M2 -- "Navegación sin VPN" --> AGYLOCK["🛑 Firewall 0-Bytes + Interceptor 0.5s solo en Antigravity IDE"]
    AGYLOCK -- "Detecta reconexión Proton VPN en USA" --> M1
```

### Ciclo *Fail-Closed* ante Caída de VPN (`< 50 ms`)

```mermaid
sequenceDiagram
    participant VPN as Túnel Proton VPN (ProTUN)
    participant WD as Watchdog Local (WidgetForm)
    participant FW as Firewall COM (KillSwitchManager)
    participant AUD as Sirena PCM (EmergencySiren)
    participant NET as Verificador Seguro (LeakScanner)

    VPN->>WD: Desconexión / Cambio de interfaz detectado
    WD->>FW: EngageLockdown() en < 50ms (Bloquea navegadores, IDE y apps)
    Note over FW: Whitelist exclusiva: ProtonVPNService / WireGuardService
    WD->>AUD: StartSiren() + Muestra Panel Rojo de Emergencia
    loop Cada 4 segundos mientras sigue bloqueado
        NET->>NET: Audita ProTUN UP + IPv4 == US + STUN == IPv4 + 0 Fugas DNS
    end
    VPN->>NET: Reconexión exitosa a servidor de EE.UU.
    NET->>FW: Veredicto 100% Seguro -> ReleaseLockdown()
    NET->>AUD: StopSiren() + Notifica "Conexión USA Restaurada"
```

---

## 🔀 Los 2 Modos de Operación (Selector de 1 Clic)

Justo debajo del encabezado del widget dispones de un conmutador directo entre ambos perfiles de trabajo:

### 1. `🛡 VPN USA (Kill Switch)` — Perfil de Desarrollo Seguro
- **Comportamiento normal**: Mientras tu túnel VPN (`ProTUN` / WireGuard / OpenVPN) esté activo con IP de **EE.UU. (`US`)**, sin exposición IPv6, con UDP STUN idéntico a IPv4 y servidores DNS consistentes, **Antigravity IDE y todas tus aplicaciones operan libremente**.
- **Ante caída de túnel o cambio de IP**:
  - Bloquea inmediatamente la salida de red de todos los procesos activos (y de cualquier proceso nuevo que se abra durante la emergencia).
  - Cierra y protege Antigravity IDE si la IP dejó de ser de EE.UU.
  - Activa la **sirena de emergencia** y el panel rojo flotante con opciones para **silenciar la sirena manteniendo el bloqueo**, **forzar verificación** o **cambiar con 1 clic al Modo Mi IP**.

### 2. `🌐 Mi IP (Bloq. Antigravity)` — Perfil de Uso Personal sin VPN
- Pensado para cuando deseas apagar la VPN y usar tu conexión residencial directa sin latencia adicional.
- **Todo tu sistema funciona con normalidad** (Chrome, Edge, Firefox, juegos, llamadas, descargas), **sin sirenas y sin bloqueos globales**.
- **Blindaje exclusivo sobre Antigravity IDE**:
  1. **Reglas de Firewall Saliente (`0 bytes`)** aplicadas a `Antigravity.exe` y `resources\bin\language_server.exe`.
  2. **Guardia de Ejecución (`500 ms`)**: Si haces doble clic por accidente sobre Antigravity mientras estás con tu IP local, intercepta e impide su apertura antes de que cargue la ventana y te recuerda activar primero tu VPN de EE.UU.
- **Rearme Inteligente**: En cuanto vuelves a encender Proton VPN y el widget verifica una IP limpia en **EE.UU.**, desbloquea Antigravity y vuelve a armar automáticamente el modo **`🛡 VPN USA (Kill Switch)`**.

---

## 📂 Estructura del Repositorio

```text
ipleak-desktop-guard/
├── assets/
│   └── widget-preview.svg       # Vista vectorial de alta resolución de los 3 estados del widget
├── docs/
│   ├── ARCHITECTURE.md          # Especificación profunda: RFC 5389 STUN, WFP Firewall COM y síntesis PCM
│   └── ci-workflow.yml          # Plantilla lista de CI/CD para GitHub Actions (windows-latest)
├── src/
│   ├── AssemblyInfo.cs          # Metadatos del ensamblado Win32/PE
│   ├── Program.cs               # Punto de entrada, Mutex Single-Instance, DPI Awareness, UAC & CLI
│   ├── LeakModels.cs            # Modelos de dominio, niveles de alerta y persistencia JSON
│   ├── LeakScanner.cs           # Motores asíncronos IPv4, IPv6, RFC 5389 UDP STUN y 21 sondas DNS
│   ├── KillSwitchManager.cs     # Controlador COM de Windows Firewall + Guardia de proceso Antigravity
│   ├── EmergencySiren.cs        # Sintetizador matemático en memoria de sirena PCM 44.1 kHz 16-bit
│   ├── UsaAlertForm.cs          # Consola flotante TopMost de emergencia y control de desbloqueo
│   └── WidgetForm.cs            # Interfaz GDI+ acelerada con esquinas DWM Win11 y anclaje Progman
├── build.ps1                    # Script de compilación nativa sin dependencias externas (csc.exe)
├── CONTRIBUTING.md              # Reglas de ingeniería para colaboradores
├── SECURITY.md                  # Política de seguridad, privacidad y cero telemetría
├── LICENSE                      # Licencia Open Source MIT
└── README.md                    # Documentación principal
```

---

## 🚀 Instalación y Compilación desde el Código Fuente

### Opción A: Descargar el Ejecutable Listo (`Releases`)
1. Descarga **`IPLeakWidget.exe`** desde la sección [**Releases**](../../releases) del repositorio.
2. Ejecútalo y acepta **una sola vez** el permiso de Administrador (UAC) para habilitar el control sobre el Firewall de Windows y registrar la tarea de inicio automático elevado (`IPLeakDesktopGuard`).

### Opción B: Compilar tú mismo en 2 segundos (100% Auditable, Cero Instaladores)
No necesitas instalar Visual Studio ni SDKs pesados. Windows 10 y Windows 11 ya incluyen el compilador nativo de C# (`csc.exe`):

```powershell
git clone https://github.com/karma4eh/ipleak-desktop-guard.git
cd ipleak-desktop-guard

# Compila dist\IPLeakWidget.exe (~118 KB) generando el ícono vectorial automáticamente
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Ejecuta una auditoría rápida por consola (IPv4 + IPv6 + STUN UDP + DNS + RAM)
.\dist\IPLeakWidget.exe --self-test

# Instala el inicio automático + acceso directo en Escritorio y abre el widget
.\dist\IPLeakWidget.exe --install-desktop
Start-Process .\dist\IPLeakWidget.exe
```

### Parámetros de Línea de Comandos (CLI)
| Flag | Descripción |
| :--- | :--- |
| *(sin argumentos)* | Inicia el widget en el escritorio (solicita elevación automática para armar el Firewall Kill Switch). |
| `--self-test` | Ejecuta la batería completa de pruebas (túnel local, IPv4, IPv6, STUN UDP, 21 sondas DNS y huella RAM) e imprime el resultado por `stdout`. |
| `--install-desktop` | Crea el acceso directo en el Escritorio y registra el inicio automático con Windows (`HKCU\...\Run` + Tarea Programada `IPLeakDesktopGuard` si está elevado). |
| `--restore-network` | Recuperación de emergencia: elimina todas las reglas del Firewall de IPLeak Guard y restaura `DefaultOutboundAction` a su estado original. |
| `--no-elevate` | Inicia en modo solo monitoreo visual sin solicitar permisos de Administrador. |

---

## 🔬 Especificaciones Técnicas Clave

- **Protocolo STUN**: Implementación directa de `RFC 5389` sobre `UdpClient` IPv4 (20 bytes `Binding Request`, Magic Cookie `0x2112A442`, decodificación `XOR-MAPPED-ADDRESS 0x0020` y `MAPPED-ADDRESS 0x0001`).
- **Seguridad TLS**: Negociación forzada a `TLS 1.2` (`0x0C00`) y `TLS 1.3` (`0x3000`) con `RequestCacheLevel.NoCacheNoStore` para impedir falsos positivos por respuestas cacheadas.
- **Aislamiento de Firewall (*Fail-Closed*)**: En bloqueo global establece `DefaultOutboundAction = BLOCK` en los perfiles Domain/Private/Public (con respaldo en `%ProgramData%\IPLeakDesktopGuard\lockdown.state` para recuperación automática ante cortes de energía), añade reglas `ALLOW` únicamente para binarios VPN en `Program Files` y reglas `BLOCK` explícitas sobre procesos activos.
- **Documentación de ingeniería detallada**: Consulta [**`docs/ARCHITECTURE.md`**](./docs/ARCHITECTURE.md) para ver la estructura de bits de los paquetes STUN, las ecuaciones de síntesis PCM de la sirena y el modelo de precedencia de Windows Filtering Platform.

---

## 📜 Licencia

Distribuido bajo la licencia **MIT** — Software 100% Open Source y auditable. Consulta el archivo [`LICENSE`](./LICENSE) para más información.
