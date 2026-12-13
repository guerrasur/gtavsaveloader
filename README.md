# GTA V Saveloader

<p align="center"><img src="docs/screen2.png" alt="GTA V Saveloader" width="380"></p>

Profile launcher for **GTA V Legacy** Story Mode. Several people can share one PC and one game install, each with their own saves, game settings and Snapmatic photos. Pick a profile, press **Play**: the launcher puts that profile's saves in place, hides while you play, and stores everything back in the profile when the game closes.

*[Español más abajo](#español)*

- Single small `.exe`, no installer, no dependencies (.NET Framework 4.8, included in Windows 10/11).
- Finds the game and the saves folder by itself (Steam, Rockstar, Epic, or a folder next to the launcher). If it can't, it asks.
- Works with the official saves folder (`Documents\Rockstar Games\GTA V\Profiles\…`) and with the RUNE Social Club emulator.
- Choose an older save to load: newer ones are left out of the game for that session, never deleted.
- Backup of everything before the first import. Nothing is ever deleted: replaced saves go to the profile's history, deleted profiles to a trash folder.
- Crash-safe: a journal records every step, and an interrupted switch is completed on the next start.
- Keyboard, mouse and gamepad. English and Spanish.
- Optional support for the Persistence4 mod (saved cars are kept per profile).

## Download

Get `GTA V Saveloader.exe` from [Releases](../../releases) and put it in any folder you like, for example next to the game folder. The first time you open it, it asks for the language. Then it asks for a profile name, and the saves you already have go into that profile.

## Controls

| Action | Keyboard | Gamepad |
|---|---|---|
| Move | ↑ ↓ | D-pad / stick |
| Select | Enter | A |
| Close section | Esc / ← | B |
| Previous / next profile | Q / E | LB / RB |
| Fullscreen | F11 | |

## Settings

From **Settings** in the menu: language, sounds, start the game with `PlayGTAV.exe` or `GTA5.exe`, game folder, saves folder, and a shortcut to the data folder. Everything is stored in `saveloader.ini` next to the exe.

### Export and import profiles

**Settings → Export profiles** saves all profiles, or only the ones you tick, to a `.zip`: their saves, game settings, Snapmatic photos and Persistence4 cars (history copies are left out). **Settings → Import profiles** opens such a `.zip` and lets you pick which profiles to add. Importing never overwrites anything: every profile comes in as a new one, renamed to "Name (2)" if the name is already taken. Use it to back up your profiles, move them to another PC, or share one with a friend.

## Splitting existing saves among several profiles

On the first run, every existing save goes to one profile. To split them, before the first run create `import.cfg` next to the exe:

```ini
profiles=Alice,Bob
; who gets the Snapmatic photos and Persistence4 cars
files=Alice
; save slot -> profile (the rest go to the first profile)
SGTA50005=Bob
SGTA50006=Bob
```

The launcher then shows an import screen where you can still change each save's owner.

## Notes

- **Cloud saves:** if you use the official Rockstar/Steam version, turn off cloud saves in the Rockstar Games Launcher. Otherwise the cloud may overwrite the saves the launcher puts in place.
- Only GTA V **Legacy** is supported (`GTA5.exe`), not the Enhanced edition.
- Data lives in the `data` folder next to the exe: `profiles`, `trash`, `unowned` (files found with no owner), `initial_backup_*` and `saveloader.log`.
- The menu uses the Chalet font, embedded in the exe. A `Chalet.otf` placed next to the exe takes precedence; if the font cannot be loaded, the menu falls back to Segoe UI.

## Building

No SDK needed: run `src\build.cmd`. It uses the C# compiler that ships with .NET Framework 4.x and writes `GTA V Saveloader.exe` one folder up.

## License

MIT. Not affiliated with or endorsed by Rockstar Games or Take-Two Interactive. The title lettering is rendered artwork; no font file is distributed.

---

## Español

Lanzador de perfiles para el modo historia de **GTA V Legacy**. Varias personas pueden compartir la misma PC y la misma instalación del juego, cada una con sus partidas, su configuración y sus fotos de Snapmatic. Elegís el perfil y apretás **Jugar**: el lanzador pone las partidas de ese perfil, se oculta mientras jugás y guarda todo en el perfil cuando cerrás el juego.

- Un solo `.exe` chico, sin instalador ni dependencias (.NET Framework 4.8, que ya viene con Windows 10/11).
- Encuentra solo el juego y la carpeta de partidas (Steam, Rockstar, Epic o una carpeta al lado del lanzador). Si no los encuentra, te pregunta.
- Funciona con la carpeta oficial de partidas (`Documentos\Rockstar Games\GTA V\Profiles\…`) y con el emulador RUNE de Social Club.
- Podés elegir una partida vieja para cargar: las más nuevas quedan fuera del juego en esa sesión, pero nunca se borran.
- Hace una copia de seguridad de todo antes de la primera importación y nunca borra nada: las partidas reemplazadas van al historial del perfil y los perfiles borrados a una papelera.
- Resiste cortes: un registro anota cada paso, y si un cambio de perfil queda a medias, lo termina la próxima vez que lo abrís.
- Teclado, mouse y joystick. Inglés y español.
- Soporte opcional para el mod Persistence4 (los autos guardados quedan en cada perfil).

### Descarga

Bajá `GTA V Saveloader.exe` de [Releases](../../releases) y ponelo en cualquier carpeta, por ejemplo al lado de la carpeta del juego. La primera vez te pregunta el idioma. Después te pide un nombre de perfil, y las partidas que ya tenés quedan guardadas en ese perfil.

### Controles

| Acción | Teclado | Joystick |
|---|---|---|
| Moverse | ↑ ↓ | Cruceta / stick |
| Elegir | Enter | A |
| Cerrar sección | Esc / ← | B |
| Perfil anterior / siguiente | Q / E | LB / RB |
| Pantalla completa | F11 | |

### Ajustes

En **Ajustes** podés cambiar el idioma, los sonidos, si el juego se abre con `PlayGTAV.exe` o con `GTA5.exe`, la carpeta del juego y la de partidas. También hay un acceso a la carpeta de datos. Todo se guarda en `saveloader.ini`, al lado del exe.

#### Exportar e importar perfiles

**Ajustes → Exportar perfiles** guarda todos los perfiles, o solo los que marques, en un `.zip`: sus partidas, la configuración del juego, las fotos de Snapmatic y los autos de Persistence4 (el historial no se incluye). **Ajustes → Importar perfiles** abre ese `.zip` y te deja elegir qué perfiles agregar. Importar nunca pisa nada: cada perfil entra como uno nuevo, y si el nombre ya existe se renombra a "Nombre (2)". Sirve para hacer copias de seguridad, pasar tus perfiles a otra PC o compartir uno con un amigo.

### Repartir partidas existentes entre varios perfiles

En la primera ejecución, todas las partidas que ya existen van a un solo perfil. Para repartirlas, antes de abrirlo por primera vez creá un `import.cfg` al lado del exe con el formato de arriba (`profiles=`, `files=`, `SGTA500NN=`). Así aparece una pantalla de importación donde podés cambiar el dueño de cada partida.

### Notas

- **Partidas en la nube:** si usás la versión oficial de Rockstar o Steam, desactivá las partidas en la nube en el Rockstar Games Launcher. Si no, la nube puede pisar las partidas que pone el lanzador.
- Solo funciona con GTA V **Legacy** (`GTA5.exe`), no con la edición Enhanced.
- Los datos están en la carpeta `data`, al lado del exe.
- El menú usa la fuente Chalet, que viene dentro del exe. Si ponés un `Chalet.otf` al lado del exe, usa ese; si la fuente no carga, usa Segoe UI.
