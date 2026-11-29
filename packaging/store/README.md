# Microsoft Store: DraftOptimizer

## Cuenta e identidad

1. Abre https://storedeveloper.microsoft.com/ y crea la cuenta de desarrollador Windows con tu cuenta Microsoft. Para un proyecto personal no comercial, selecciona Individual; si publicas en relación con un negocio o profesión, revisa los criterios de Company. Completa la verificación de identidad y los acuerdos del portal.
2. En Partner Center, Apps and games, elige New product → MSIX or PWA app. Reserva DraftOptimizer si está disponible. Si utilizas otro nombre, actualiza también DisplayName en Package.appxmanifest.
3. Abre Product management → Product identity y copia los valores exactos. No son el correo electrónico ni el nombre del repositorio.
4. La identidad real ya está configurada: `MattPublisher.DraftOptimizer`, `CN=59AED0A7-0E86-4AD7-AC9B-E2A187A9F399`, `MattPublisher`. No necesitas crear variables en GitHub para este producto. Para sustituirla opcionalmente, usa Settings → Secrets and variables → Actions → Variables:

| Variable | Valor de Partner Center |
|---|---|
| STORE_IDENTITY_NAME | Package/Identity/Name |
| STORE_PUBLISHER | Package/Identity/Publisher (incluye CN=) |
| STORE_PUBLISHER_DISPLAY_NAME | Package/Properties/PublisherDisplayName |

Estos valores son identidad pública, no contraseñas. No se requieren secretos ni certificados para generar el MSIX para la Store.

## Generar el paquete

### Desde Visual Studio

Abre `DraftOptimizer.Store.slnx` con la carga de trabajo de escritorio .NET, las herramientas de empaquetado MSIX y Windows SDK 10.0.26100. Selecciona **Release | x64**. En el proyecto **DraftOptimizer.Package**, abre **Publish → Create App Packages** y elige el envío a Microsoft Store. Usa la aplicación reservada y la versión indicada en `Package.appxmanifest`, o increméntala si ya está en Partner Center. El archivo `.msixupload` se genera bajo `artifacts/store/visual-studio`.

### Desde GitHub Actions o PowerShell

Sube los cambios al repositorio. En Actions ejecuta **Microsoft Store MSIX**, elige la rama y una versión como `0.2.0.0`. Cada actualización debe incrementar la versión y el último componente debe ser 0. Descarga el artifact `DraftOptimizer-Microsoft-Store`, extrae el ZIP y envía el archivo `.msix` a Partner Center. El archivo `.sha256` permite comprobar su integridad.

Para generar localmente: instala .NET SDK 10 y Windows SDK con MakeAppx, y ejecuta desde la raíz:

```powershell
./packaging/store/Build-StorePackage.ps1 -PackageVersion '0.2.0.0'
```

La publicación incluye el runtime de .NET x64, sin requerir que el usuario lo instale. El paquete se valida con MakeAppx. No se firma localmente: Microsoft lo firma tras la certificación. No distribuyas este MSIX sin firmar como instalador en GitHub; el ZIP portable conserva su flujo independiente y no adquiere firma por crear un MSIX.

`-ValidationOnly` permite comprobar el empaquetado con una identidad ficticia indicada explícitamente por parámetros. El archivo lleva `VALIDATION-ONLY` en el nombre y no sirve para enviar a la Store. El script impide usar esa identidad en una ejecución normal.

## Preparar la ficha y certificación

En la aplicación reservada, Start submission:

- Pricing and availability: elige precio (Free si corresponde), países y disponibilidad.
- Properties: completa categoría y requisitos. Windows x64; League instalado y abierto para importar. La app puede mostrar sus pantallas sin League.
- Age ratings: contesta el cuestionario IARC según las funciones reales.
- Packages: sube el MSIX con la identidad correcta.
- Store listings: nombre reservado, descripción, características, capturas reales sin información privada y URL pública de privacidad. Publica y revisa PRIVACY.md antes de usar su URL. Las credenciales y claves no deben aparecer en capturas.
- Submission options: añade las notas de revisión siguientes, ajustándolas a lo realmente probado. Revisa la publicación y envíala tú desde el portal.

Descripción sugerida:

> DraftOptimizer ayuda a preparar partidas de League of Legends con estadísticas de campeones, favoritos y perfiles personales. Permite consultar recomendaciones y configurar objetos, runas y hechizos de invocador mediante el cliente local de League. Requiere conexión a Internet para descargar estadísticas y League instalado y abierto para importar configuraciones. Es un proyecto independiente, no afiliado a Riot Games.

Notas para revisión (inglés):

> This is a WPF desktop companion application for League of Legends. The runFullTrust capability is required to retain desktop functionality, read the user's local League client lockfile, and communicate with the running client through its authenticated local HTTPS API. It does not require administrator privileges. To test imports, install and open League of Legends, then open champion select and select/lock a champion. If automatic detection fails, use "Ruta de League" to select the lockfile path. Statistics and build data require Internet access. Firebase sign-in is optional for public dataset downloads and is used for account-specific features. Please review the disclosed automation features in the application and its documentation. Riot registration does not constitute Microsoft Store certification.

## Pruebas pendientes antes de enviar

MakeAppx valida el formato, no el funcionamiento ni la aceptación de Microsoft. Prueba una instalación empaquetada en una máquina de pruebas y ejecuta Windows App Certification Kit (incluido en Windows SDK). Para pruebas locales usa un certificado de desarrollo en un entorno de pruebas o las herramientas de despliegue de Visual Studio; no publiques un certificado de pruebas como solución para usuarios. El MSIX para Partner Center no es instalable directamente con doble clic sin una firma de confianza.

Comprueba: arranque sin .NET instalado; carga del catálogo; descarga pública Firestore; sesión opcional; selección manual del lockfile; conexión HTTPS a League; importaciones de runas, objetos y hechizos tanto antes como después del lock; logs y perfiles; persistencia tras reiniciar y actualizar; comportamiento al desinstalar. MSIX puede virtualizar AppData: no asumas que comparte sesión o datos con la versión portable. No ejecutes simultáneamente ambas versiones durante estas pruebas. No se solicitan capacidades adicionales ni cambios al antivirus.

No se ha automatizado el envío a Partner Center ni la aceptación de acuerdos. La identidad real, las capturas, la URL de privacidad, la clasificación y la revisión final dependen de tu cuenta y tus decisiones. La capacidad restringida runFullTrust debe justificarse; Microsoft decide la aprobación.

Referencias: https://learn.microsoft.com/en-us/windows/apps/publish/get-started?tabs=individual,msix-pwa-getting-started · https://learn.microsoft.com/en-us/windows/apps/publish/store-readiness-checklist · https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options
