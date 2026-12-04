// "What's new" screen: page 1 = last 3 changelogs, page 2 = animated "report bugs on GitHub" with a button that opens the issues page.
// Opened by DispatchUISystem (binding realisticEMS.news) after the setup screen or once per version; closing sends closeNews.
// Same window as the setup screen (styles come from intro.scss). Gameface: no CSS grid/gap/variables, SVG animated through attributes.
import { useEffect, useRef, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { pick, useLang } from "./i18n";
import "./intro.scss";
import "./news.scss";

const news$ = bindValue<boolean>("realisticEMS", "news", false);
const newsBug$ = bindValue<boolean>("realisticEMS", "newsBug", false);
// Direct report (LogExport.Send): screenshot list from ReportShots (url empty until the thumbnail is made), consent, send progress.
const shots$ = bindValue<string>("realisticEMS", "shots", "[]");
const canSend$ = bindValue<boolean>("realisticEMS", "canSend", false);
const reportState$ = bindValue<string>("realisticEMS", "reportState", "");
const MAX_SHOTS = 3; // ReportShots.Max
type Shot = { name: string; url: string; time: string };

type Section = { kind: "new" | "fixed" | "removed"; items: string[] };
type Entry = { v: string; en: Section[]; de: Section[]; fr?: Section[]; es?: Section[] };

// Newest first. Keep only the last 3 here; older ones live on GitHub. When adding a version, also bump Mod.Version (Mod.cs).
const LOG: Entry[] = ([
    {
        v: "26.0.6b",
        en: [
            { kind: "new", items: [
                "Languages: French and Spanish. Option \"Language\": \"Game\" follows the game language.",
                "Ambulance: response time affects wellbeing. On time lifts the patient's household, every minute late costs.",
                "Ambulance: cardiac arrest survival. Chances drop 10 % per minute until the first ambulance arrives, 5 % with bystander CPR.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Sprachen: Französisch und Spanisch. Option \"Sprache\": \"Spiel\" folgt der Spielsprache.",
                "Rettung: Hilfsfrist beeinflusst das Wohlbefinden. Pünktlich hebt es den Haushalt des Patienten, jede Minute zu spät kostet.",
                "Rettung: Überleben bei Herzstillstand. Die Chance sinkt um 10 % pro Minute bis zum ersten RTW, mit Laienreanimation um 5 %.",
            ] },
        ],
        fr: [
            { kind: "new", items: [
                "Langues : français et espagnol. Option « Langue » : « Jeu » suit la langue du jeu.",
                "Ambulance : le délai d'intervention influe sur le bien-être. À l'heure, le foyer du patient y gagne ; chaque minute de retard coûte.",
                "Ambulance : survie à l'arrêt cardiaque. Les chances baissent de 10 % par minute jusqu'à la première ambulance, de 5 % avec une RCP par un témoin.",
            ] },
        ],
        es: [
            { kind: "new", items: [
                "Idiomas: francés y español. Opción «Idioma»: «Juego» sigue el idioma del juego.",
                "Ambulancia: el tiempo de respuesta afecta al bienestar. A tiempo mejora el hogar del paciente; cada minuto de retraso cuesta.",
                "Ambulancia: supervivencia en parada cardíaca. Las probabilidades bajan un 10 % por minuto hasta la primera ambulancia, un 5 % con RCP de testigos.",
            ] },
        ],
    },
    {
        v: "26.0.5b",
        en: [
            { kind: "new", items: [
                "Realistic Emergency Services: the mod has a new name. Ambulance, police and fire brigade in one system.",
                "Fire: setup time at fires, 0 to 15 minutes of size-up and hose lines before the attack. High-rises get a large first alarm.",
                "Fire: option \"Closest station responds\": stations ignore districts, the nearest one rolls.",
                "Fire: option \"Fire helicopters only for wildfires\": they stay at base unless a forest burns.",
                "Ambulance: nearest fitting hospital, chosen by drive time. Critical patients still reach a big one.",
                "Interface: your own dashboard. Drag, resize and restyle widgets in edit mode, add new ones from a carousel with live previews.",
                "Interface: operations page with calls, units and places in one place, cross-linked.",
                "Interface: every mod option now lives inside the EMS panel. Accent colour in six palettes, light and dark.",
                "Interface: callsign builder. Snap blocks together, one button names every station.",
                "Traffic: cars park aside. Stopped cars pull into free spaces and drive on afterwards.",
            ] },
            { kind: "fixed", items: [
                "Ambulance: the helicopter flies along as backup for Delta/Echo calls and lands in parks or on a closed road.",
                "Ambulance: locked doors wait. No care until police and fire have opened the door.",
                "Ambulance: no jam at the depot. A unit held up by a car drives on after about 20 s.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Realistic Emergency Services: der Mod hat einen neuen Namen. Rettung, Polizei und Feuerwehr in einem System.",
                "Feuerwehr: Aufbauzeit bei Bränden, 0 bis 15 Minuten Erkundung und Schlauchverlegung vor dem Löschangriff. Hochhäuser bekommen einen großen ersten Alarm.",
                "Feuerwehr: Option \"Nächste Wache rückt aus\": Wachen ignorieren Bezirke, die nächste fährt.",
                "Feuerwehr: Option \"Löschhubschrauber nur bei Waldbrand\": sie bleiben in der Basis, solange kein Wald brennt.",
                "Rettung: nächstes passendes Krankenhaus nach Fahrzeit. Kritische Patienten kommen weiter in ein großes.",
                "Oberfläche: eigenes Dashboard. Widgets im Bearbeitungsmodus verschieben, in der Größe ändern und gestalten, neue aus einem Karussell mit Live-Vorschau hinzufügen.",
                "Oberfläche: Einsatzlage mit Einsätzen, Einheiten und Orten auf einer Seite, mit Querverweisen.",
                "Oberfläche: alle Mod-Optionen sind jetzt im EMS-Fenster. Akzentfarbe in sechs Paletten, hell und dunkel.",
                "Oberfläche: Rufnamen-Baukasten. Bausteine zusammenstecken, ein Klick benennt alle Wachen.",
                "Verkehr: Autos parken beiseite. Stehende Fahrzeuge fahren in freie Lücken und danach weiter.",
            ] },
            { kind: "fixed", items: [
                "Rettung: der Hubschrauber fliegt bei Delta/Echo als Reserve mit und landet in Parks oder auf einer gesperrten Straße.",
                "Rettung: verschlossene Türen warten. Keine Versorgung, bis Polizei und Feuerwehr die Tür geöffnet haben.",
                "Rettung: kein Stau an der Wache. Eine von einem Auto aufgehaltene Einheit fährt nach etwa 20 s weiter.",
            ] },
        ],
        fr: [
            { kind: "new", items: [
                "Realistic Emergency Services : le mod a un nouveau nom. Ambulance, police et pompiers dans un seul système.",
                "Pompiers : temps d'établissement sur les incendies, 0 à 15 minutes de reconnaissance et d'établissement des tuyaux avant l'attaque. Les tours reçoivent une grosse première alarme.",
                "Pompiers : option « La caserne la plus proche intervient » : les casernes ignorent les districts, la plus proche part.",
                "Pompiers : option « Hélicoptères bombardiers d'eau seulement pour les feux de forêt » : ils restent à la base tant qu'aucune forêt ne brûle.",
                "Ambulance : hôpital adapté le plus proche, choisi selon le temps de trajet. Les patients critiques vont toujours dans un grand hôpital.",
                "Interface : votre propre tableau de bord. Déplacez, redimensionnez et restylez les widgets en mode édition, ajoutez-en depuis un carrousel avec aperçu en direct.",
                "Interface : page Opérations avec interventions, unités et lieux au même endroit, reliés entre eux.",
                "Interface : toutes les options du mod sont dans le panneau EMS. Couleur d'accent en six palettes, en clair et en sombre.",
                "Interface : générateur d'indicatifs. Assemblez des blocs, un bouton nomme toutes les stations.",
                "Circulation : les voitures se rangent. Les voitures arrêtées se garent dans les places libres puis repartent.",
            ] },
            { kind: "fixed", items: [
                "Ambulance : l'hélicoptère accompagne en renfort les appels Delta/Echo et se pose dans les parcs ou sur une route fermée.",
                "Ambulance : portes verrouillées. Pas de soins avant que la police et les pompiers aient ouvert la porte.",
                "Ambulance : plus de bouchon à la base. Une unité bloquée par une voiture repart après environ 20 s.",
            ] },
        ],
        es: [
            { kind: "new", items: [
                "Realistic Emergency Services: el mod tiene un nombre nuevo. Ambulancia, policía y bomberos en un solo sistema.",
                "Bomberos: tiempo de despliegue en incendios, de 0 a 15 minutos de reconocimiento y tendido de mangueras antes del ataque. Los rascacielos reciben una primera alarma grande.",
                "Bomberos: opción «Responde el parque más cercano»: los parques ignoran los distritos, sale el más cercano.",
                "Bomberos: opción «Helicópteros de extinción solo para incendios forestales»: se quedan en la base mientras no arda un bosque.",
                "Ambulancia: hospital adecuado más cercano, elegido por tiempo de trayecto. Los pacientes críticos siguen yendo a uno grande.",
                "Interfaz: tu propio panel. Mueve, redimensiona y cambia el estilo de los widgets en modo edición, añade otros desde un carrusel con vista previa en vivo.",
                "Interfaz: página de operaciones con avisos, unidades y lugares en un solo sitio, enlazados.",
                "Interfaz: todas las opciones del mod están en el panel EMS. Color de acento en seis paletas, en claro y en oscuro.",
                "Interfaz: generador de indicativos. Une bloques, un botón nombra todas las bases.",
                "Tráfico: los coches se apartan. Los coches parados se meten en huecos libres y luego siguen.",
            ] },
            { kind: "fixed", items: [
                "Ambulancia: el helicóptero acompaña como refuerzo en avisos Delta/Echo y aterriza en parques o en una calle cortada.",
                "Ambulancia: puertas cerradas. No hay atención hasta que policía y bomberos abren la puerta.",
                "Ambulancia: sin atascos en la base. Una unidad bloqueada por un coche sigue tras unos 20 s.",
            ] },
        ],
    },
    {
        v: "26.0.4b",
        en: [
            { kind: "new", items: [
                "Volunteer fire brigade: make any fire station volunteer. Crews drive in first, the roof siren sounds, upkeep drops. Its ambulances still leave at once.",
                "Help from neighbours: choose in setup whether outside ambulances and hospitals help out.",
                "Bug reports from the game: add up to 3 screenshots and a note, then send. Only with your consent.",
                "Crash safety net: a failing module restarts on its own and tells you.",
                "City theme vehicles: police, fire engines and helicopters match your city.",
                "2D map redrawn: smooth parks and water, roads by class like a street map.",
                "Dark mode everywhere: setup and What's new follow the panel.",
                "Angled scene parking on narrow sidewalks. Bus stops, trees and parked cars stay free.",
                "One police patrol serves every patient in a building.",
            ] },
            { kind: "fixed", items: [
                "Units parked aside can be clicked again.",
                "Units no longer drive on to a finished call.",
                "The road block at fires holds: only blue lights enter.",
                "Units on another call no longer wait endlessly at closed streets.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Freiwillige Feuerwehr: jede Feuerwache kann freiwillig werden. Die Mannschaft fährt zuerst ein, die Dachsirene heult, die Unterhaltskosten sinken. Ihre RTW fahren weiter sofort aus.",
                "Hilfe von Nachbarn: im Setup wählen, ob RTW und Krankenhäuser von außerhalb aushelfen.",
                "Fehlerberichte aus dem Spiel: bis zu 3 Screenshots und eine Notiz anhängen und senden. Nur mit deiner Zustimmung.",
                "Absturz-Sicherung: ein fehlerhaftes Modul startet von selbst neu und sagt Bescheid.",
                "Fahrzeuge nach Stadt-Thema: Polizei, Löschfahrzeuge und Hubschrauber passen zu deiner Stadt.",
                "2D-Karte neu gezeichnet: glatte Parks und Gewässer, Straßen nach Klasse wie ein Stadtplan.",
                "Dunkler Modus überall: Setup und Was ist neu folgen dem Panel.",
                "Schräg parken auf schmalen Gehsteigen. Bushaltestellen, Bäume und parkende Autos bleiben frei.",
                "Eine Polizeistreife betreut alle Patienten eines Gebäudes.",
            ] },
            { kind: "fixed", items: [
                "Abseits geparkte Einheiten lassen sich wieder anklicken.",
                "Einheiten fahren nicht mehr zu einem beendeten Einsatz weiter.",
                "Die Straßensperre bei Bränden hält: nur Blaulicht fährt hinein.",
                "Einheiten im Einsatz warten nicht mehr endlos an gesperrten Straßen.",
            ] },
        ],
        fr: [
            { kind: "new", items: [
                "Pompiers volontaires : toute caserne peut devenir volontaire. L'équipe arrive d'abord à la caserne, la sirène du toit retentit, l'entretien baisse. Ses ambulances partent toujours immédiatement.",
                "Aide des voisins : choisissez dans la configuration si les ambulances et hôpitaux extérieurs viennent en aide.",
                "Rapports de bug depuis le jeu : ajoutez jusqu'à 3 captures d'écran et une note, puis envoyez. Uniquement avec votre accord.",
                "Filet de sécurité : un module qui plante redémarre tout seul et vous prévient.",
                "Véhicules selon le thème de la ville : police, engins incendie et hélicoptères correspondent à votre ville.",
                "Carte 2D redessinée : parcs et eau lissés, routes par catégorie comme un plan de ville.",
                "Mode sombre partout : la configuration et les nouveautés suivent le panneau.",
                "Stationnement en biais sur les trottoirs étroits. Arrêts de bus, arbres et voitures garées restent libres.",
                "Une patrouille de police s'occupe de tous les patients d'un bâtiment.",
            ] },
            { kind: "fixed", items: [
                "Les unités garées sur le côté sont de nouveau cliquables.",
                "Les unités ne se rendent plus à une intervention terminée.",
                "Le barrage routier sur les incendies tient : seuls les gyrophares passent.",
                "Les unités en intervention n'attendent plus indéfiniment devant les rues fermées.",
            ] },
        ],
        es: [
            { kind: "new", items: [
                "Bomberos voluntarios: cualquier parque puede ser voluntario. La dotación llega primero al parque, suena la sirena del tejado y baja el mantenimiento. Sus ambulancias siguen saliendo al momento.",
                "Ayuda de los vecinos: elige en la configuración si ambulancias y hospitales de fuera ayudan.",
                "Informes de errores desde el juego: añade hasta 3 capturas y una nota, y envía. Solo con tu consentimiento.",
                "Red de seguridad: un módulo que falla se reinicia solo y te avisa.",
                "Vehículos según el tema de la ciudad: policía, autobombas y helicópteros encajan con tu ciudad.",
                "Mapa 2D redibujado: parques y agua suaves, calles por categoría como un plano.",
                "Modo oscuro en todas partes: la configuración y las novedades siguen al panel.",
                "Aparcamiento en diagonal en aceras estrechas. Paradas de bus, árboles y coches aparcados quedan libres.",
                "Una patrulla de policía atiende a todos los pacientes de un edificio.",
            ] },
            { kind: "fixed", items: [
                "Las unidades aparcadas a un lado se pueden volver a pulsar.",
                "Las unidades ya no siguen hacia un aviso terminado.",
                "El corte de calle en incendios aguanta: solo entran vehículos con luces.",
                "Las unidades en servicio ya no esperan sin fin ante calles cortadas.",
            ] },
        ],
    },
    {
        v: "26.0.3b",
        en: [
            { kind: "new", items: [
                "Fire alarm levels: more engines and police, scaled by building and street. Still burning? Next alarm. Police hold the scene as long as it burns.",
                "Street closed at fires: through traffic detours, responders still get in.",
                "Highway crashes: from rear-end to pileup, with closed lanes, police and road maintenance.",
                "Rescue helicopter (experimental): doctor and patient flights. Lands on sports fields, police drive the doctor. Island clinics fly out critical patients.",
                "Ambulance Station: a small base for one unit, listed with the clinic.",
                "Station options: ambulances with a doctor (NAW), a NEF at the fire station, and the fire brigade livery for their ambulances.",
                "Road reach: no units are sent across the water.",
                "The building panel shows your bed slider.",
            ] },
            { kind: "fixed", items: [
                "NEFs and helicopters no longer pull ambulances off a call.",
                "Highway Rettungsgasse is wider and steadier.",
                "Smoother frame rates in big cities.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Brandalarm-Stufen: mehr Löschfahrzeuge und Polizei, je nach Gebäude und Straße. Brennt es noch? Nächste Alarmstufe. Die Polizei bleibt, solange es brennt.",
                "Straßensperre bei Bränden: Durchgangsverkehr fährt außen herum, Einsatzkräfte kommen durch.",
                "Unfälle auf der Autobahn: vom Auffahrunfall bis zur Massenkarambolage, mit gesperrten Spuren, Polizei und Straßendienst.",
                "Rettungshubschrauber (experimentell): Notarzt- und Patientenflüge. Landet auf Sportplätzen, die Polizei bringt den Notarzt. Kliniken auf Inseln fliegen kritische Patienten aus.",
                "Rettungsstelle: kleine Wache für eine Einheit, bei der Klinik gelistet.",
                "Wachen-Optionen: RTW mit Notarzt (NAW), ein NEF an der Feuerwache und die Feuerwehr-Lackierung für deren RTW.",
                "Straßenerreichbarkeit: keine Einheiten über das Wasser.",
                "Das Gebäudefenster zeigt deinen Betten-Regler.",
            ] },
            { kind: "fixed", items: [
                "NEF und Hubschrauber ziehen keine RTW mehr aus dem Einsatz.",
                "Rettungsgasse auf der Autobahn ist breiter und stabiler.",
                "Flüssigere Bildraten in großen Städten.",
            ] },
        ],
        fr: [
            { kind: "new", items: [
                "Niveaux d'alarme incendie : plus d'engins et de police, selon le bâtiment et la rue. Ça brûle encore ? Alarme suivante. La police garde les lieux tant que ça brûle.",
                "Rue fermée lors des incendies : la circulation est déviée, les secours passent.",
                "Accidents sur autoroute : du carambolage léger au carambolage géant, avec voies fermées, police et entretien routier.",
                "Hélicoptère de secours (expérimental) : vols médecin et patient. Se pose sur les terrains de sport, la police conduit le médecin. Les cliniques sur les îles évacuent les patients critiques par les airs.",
                "Poste d'ambulance : une petite base pour une unité, listée avec la clinique.",
                "Options de station : ambulances avec médecin (NAW), un véhicule médecin à la caserne et la livrée pompiers pour leurs ambulances.",
                "Accessibilité routière : aucune unité n'est envoyée de l'autre côté de l'eau.",
                "Le panneau du bâtiment affiche votre curseur de lits.",
            ] },
            { kind: "fixed", items: [
                "Les véhicules médecin et les hélicoptères ne retirent plus d'ambulance d'une intervention.",
                "Le couloir de secours sur autoroute est plus large et plus stable.",
                "Fréquence d'images plus fluide dans les grandes villes.",
            ] },
        ],
        es: [
            { kind: "new", items: [
                "Niveles de alarma de incendio: más autobombas y policía según el edificio y la calle. ¿Sigue ardiendo? Siguiente alarma. La policía mantiene la zona mientras arda.",
                "Calle cortada en incendios: el tráfico se desvía, los servicios de emergencia pasan.",
                "Accidentes en autopista: desde un alcance hasta un choque múltiple, con carriles cortados, policía y mantenimiento de carreteras.",
                "Helicóptero sanitario (experimental): vuelos con médico y con paciente. Aterriza en campos de deporte, la policía lleva al médico. Las clínicas en islas evacuan por aire a los pacientes críticos.",
                "Base de ambulancias: una base pequeña para una unidad, junto a la clínica.",
                "Opciones de base: ambulancias con médico (NAW), un vehículo médico en el parque de bomberos y la librea de bomberos para sus ambulancias.",
                "Alcance por carretera: no se envían unidades al otro lado del agua.",
                "El panel del edificio muestra tu control de camas.",
            ] },
            { kind: "fixed", items: [
                "Los vehículos médicos y los helicópteros ya no sacan ambulancias de un aviso.",
                "El corredor de emergencia en autopista es más ancho y estable.",
                "Más fluidez en ciudades grandes.",
            ] },
        ],
    },
    {
        v: "26.0.2b",
        en: [
            { kind: "new", items: [
                "Rettungsgasse reworked: on highways every traffic jam forms the corridor, on multi-lane roads as soon as an emergency vehicle comes. Left lane goes left, all others right, trucks included. Ramps stay clear, convoys pass together.",
                "Narrow roads: both directions pull to the kerb and the emergency vehicle drives on the centre line. If the road is too narrow, the queue turns off at the next junction.",
                "Oncoming overtake: with trucks or buses in the queue the oncoming lane is closed and the whole queue is passed.",
                "Driving aids now cover every vehicle with lights: ambulance, emergency doctor, police and fire brigade.",
                "Option \"Siren only when needed\": in jams, overtakes and at red lights.",
                "Left-hand traffic cities are mirrored automatically.",
                "Dispatch panel in Material 3 with light and dark mode, plus a 3D city map.",
                "Call info (code, phase, units, times) in the selected vehicle panel.",
            ] },
            { kind: "fixed", items: ["\"Export log\" now writes a SHA-256 hash file instead of a signature."] },
        ],
        de: [
            { kind: "new", items: [
                "Rettungsgasse überarbeitet: Auf der Autobahn bildet jeder Stau die Gasse, auf mehrspurigen Straßen sobald ein Einsatzfahrzeug kommt. Linke Spur nach links, alle anderen nach rechts, Lkw inklusive. Rampen bleiben frei, Kolonnen fahren gemeinsam durch.",
                "Schmale Straßen: Beide Richtungen fahren an den Rand, das Einsatzfahrzeug fährt auf der Mittellinie. Ist die Straße zu eng, biegt die Kolonne an der nächsten Kreuzung ab.",
                "Überholen auf der Gegenfahrbahn: Stehen Lkw oder Busse in der Kolonne, wird die Gegenfahrbahn gesperrt und die ganze Kolonne überholt.",
                "Die Fahrhilfen gelten für alle Fahrzeuge mit Blaulicht: RTW, NEF, Polizei und Feuerwehr.",
                "Option \"Sirene nur bei Bedarf\": im Stau, beim Überholen und an roten Ampeln.",
                "Städte mit Linksverkehr werden automatisch gespiegelt.",
                "Einsatzpanel in Material 3 mit hellem und dunklem Modus, dazu eine 3D-Stadtkarte.",
                "Einsatzinfo (Code, Phase, Einheiten, Zeiten) im Fahrzeugfenster.",
            ] },
            { kind: "fixed", items: ["\"Protokoll exportieren\" schreibt jetzt eine SHA-256-Hashdatei statt einer Signatur."] },
        ],
    },
    {
        v: "26.0.1b",
        en: [
            { kind: "new", items: [
                "Call volume option: Few, Balanced or Many sick and injured calls (about half, as vanilla, about twice). Deaths are not affected.",
                "Setup screen on the first game load, and again from the Dashboard of the EMS panel.",
                "This \"What's new\" screen after every update.",
                "Fire engines get no emergency corridor (too big). They overtake on a free lane, or on the oncoming lane for any standing queue.",
                "Anything on the oncoming lane ahead of an overtaking ambulance now stops and keeps right.",
                "\"Export log\" button in the options for signed bug-report logs. The Debug page now needs the debug password.",
            ] },
            { kind: "fixed", items: [
                "Blue lights stayed on after a call or while driving home without a critical patient.",
                "Ambulances slid sideways the whole way out of a queue. They now pull out diagonally.",
                "Parked vehicles could teleport far away and reappear somewhere else. Parking is now limited to a short distance.",
                "Emergency corridor on roads with two or more lanes: cars now move far enough aside, and a green light no longer breaks it up.",
                "Ambulances hopped between lanes when overtaking a queue and could not turn from the wrong lane on wide junctions.",
                "Emergency doctor cars from a saved game were dispatched and sent home in an endless loop.",
            ] },
            { kind: "removed", items: ["Drive-through last resort and its two options. Police emergency driving no longer includes it."] },
        ],
        de: [
            { kind: "new", items: [
                "Einsatzhäufigkeit: Wenige, Ausgewogen oder Viele Kranken- und Verletztenmeldungen (etwa halb so viele, wie Vanilla, etwa doppelt so viele). Todesfälle sind nicht betroffen.",
                "Einrichtungsassistent beim ersten Spielstart, erneut über das Dashboard des EMS-Fensters.",
                "Dieser \"Was ist neu\"-Bildschirm nach jedem Update.",
                "Feuerwehrautos bekommen keine Rettungsgasse (zu groß). Sie überholen auf einer freien Spur oder bei stehender Kolonne auf der Gegenfahrbahn.",
                "Alles auf der Gegenfahrbahn vor einem überholenden RTW hält jetzt an und fährt nach rechts.",
                "Schaltfläche \"Protokoll exportieren\" in den Optionen für signierte Fehlerberichte. Die Debug-Seite braucht jetzt das Debug-Passwort.",
            ] },
            { kind: "fixed", items: [
                "Blaulicht blieb nach dem Einsatz oder auf der Heimfahrt ohne kritischen Patienten an.",
                "RTW rutschten beim Ausscheren aus der Schlange seitlich entlang. Sie fahren jetzt diagonal heraus.",
                "Parkende Fahrzeuge konnten weit wegspringen und woanders auftauchen. Das Parken ist jetzt auf kurze Distanz begrenzt.",
                "Rettungsgasse auf Straßen mit zwei oder mehr Spuren: Autos weichen jetzt weit genug aus, eine grüne Ampel löst sie nicht mehr auf.",
                "RTW sprangen beim Überholen einer Kolonne zwischen den Spuren hin und her und konnten auf breiten Kreuzungen nicht von der falschen Spur abbiegen.",
                "Notarztwagen aus einem Spielstand wurden endlos alarmiert und wieder heimgeschickt.",
            ] },
            { kind: "removed", items: ["Durchfahren als letzter Ausweg samt zwei Optionen. Polizei-Einsatzfahrt enthält es nicht mehr."] },
        ],
    },
    {
        v: "26.0.0b",
        en: [{ kind: "new", items: [
            "First public beta: ambulance depots, AMPDS call codes, emergency doctor cars, on-scene care, scene parking and emergency driving.",
        ] }],
        de: [{ kind: "new", items: [
            "Erste öffentliche Beta: Rettungswachen, AMPDS-Einsatzcodes, Notarztwagen, Versorgung vor Ort, Parken am Einsatzort und Einsatzfahrt.",
        ] }],
    },
] as Entry[]).slice(0, 3);

const TXT = {
    en: {
        logTitle: "What's new", logSub: "Latest changes in Realistic EMS", latest: "Latest", ok: "OK",
        older: "Older versions are listed on GitHub.", releases: "Releases",
        kinds: { new: "New", fixed: "Fixed", removed: "Removed" },
        bugTitle: "Found a bug?", bugSub: "Send a report straight from the game, or open an issue on GitHub.",
        bug1: "Open the Issues page and describe what happened.", bug2: "Please attach the log file:", bug3: "Turn on Debug logging in the options, then press Export log and attach that folder.",
        open: "Open GitHub Issues", close: "Close",
        send: "Send report", notePh: "Describe what happened (optional, but very helpful)", sending: "Sending…", addShots: "Add screenshots", pickTitle: "Choose screenshots",
        pickSub: `Up to ${MAX_SHOTS}, newest first. Sent smaller, about 800 px wide.`, done: "Done", cancel: "Cancel",
        noShots: "No screenshots yet. Take one in photo mode, then come back.", loading: "Loading…",
        noConsent: "To send directly, tick \"I agree to sending reports\" in Options → Realistic EMS.",
        states: { sent: "Report sent. Thank you!", failed: "Sending failed. Check your connection or use GitHub.", cancelled: "Not sent.", noconsent: "Consent missing: see Options → Realistic EMS.", sending: "Sending…" } as Record<string, string>,
    },
    de: {
        logTitle: "Was ist neu", logSub: "Neuigkeiten in Realistic EMS", latest: "Neu", ok: "OK",
        older: "Ältere Versionen findest du auf GitHub.", releases: "Releases",
        kinds: { new: "Neu", fixed: "Behoben", removed: "Entfernt" },
        bugTitle: "Fehler gefunden?", bugSub: "Sende einen Bericht direkt aus dem Spiel oder eröffne ein Issue auf GitHub.",
        bug1: "Öffne die Issues-Seite und beschreibe, was passiert ist.", bug2: "Hänge bitte die Logdatei an:", bug3: "Schalte in den Optionen Debug-Protokoll ein, klicke auf Protokoll exportieren und hänge den neuen Ordner an.",
        open: "GitHub Issues öffnen", close: "Schließen",
        send: "Bericht senden", notePh: "Beschreibe, was passiert ist (optional, aber sehr hilfreich)", sending: "Wird gesendet…", addShots: "Screenshots hinzufügen", pickTitle: "Screenshots auswählen",
        pickSub: `Bis zu ${MAX_SHOTS}, neueste zuerst. Werden verkleinert gesendet, etwa 800 px breit.`, done: "Fertig", cancel: "Abbrechen",
        noShots: "Noch keine Screenshots. Mach einen im Fotomodus und komm zurück.", loading: "Wird geladen…",
        noConsent: "Zum direkten Senden in Optionen → Realistic EMS \"Ich stimme dem Senden von Berichten zu\" anhaken.",
        states: { sent: "Bericht gesendet. Danke!", failed: "Senden fehlgeschlagen. Prüfe die Verbindung oder nutze GitHub.", cancelled: "Nicht gesendet.", noconsent: "Zustimmung fehlt: siehe Optionen → Realistic EMS.", sending: "Wird gesendet…" } as Record<string, string>,
    },
    fr: {
        logTitle: "Nouveautés", logSub: "Derniers changements de Realistic EMS", latest: "Nouveau", ok: "OK",
        older: "Les versions plus anciennes sont sur GitHub.", releases: "Versions",
        kinds: { new: "Nouveau", fixed: "Corrigé", removed: "Retiré" },
        bugTitle: "Un bug ?", bugSub: "Envoyez un rapport directement depuis le jeu, ou ouvrez un ticket sur GitHub.",
        bug1: "Ouvrez la page Issues et décrivez ce qui s'est passé.", bug2: "Joignez le fichier journal :", bug3: "Activez la journalisation Debug dans les options, puis cliquez sur Exporter le journal et joignez ce dossier.",
        open: "Ouvrir GitHub Issues", close: "Fermer",
        send: "Envoyer le rapport", notePh: "Décrivez ce qui s'est passé (facultatif, mais très utile)", sending: "Envoi…", addShots: "Ajouter des captures", pickTitle: "Choisir des captures",
        pickSub: `Jusqu'à ${MAX_SHOTS}, les plus récentes d'abord. Envoyées réduites, environ 800 px de large.`, done: "Terminé", cancel: "Annuler",
        noShots: "Pas encore de capture. Prenez-en une en mode photo, puis revenez.", loading: "Chargement…",
        noConsent: "Pour envoyer directement, cochez « J'accepte l'envoi de rapports » dans Options → Realistic EMS.",
        states: { sent: "Rapport envoyé. Merci !", failed: "Échec de l'envoi. Vérifiez votre connexion ou utilisez GitHub.", cancelled: "Non envoyé.", noconsent: "Accord manquant : voir Options → Realistic EMS.", sending: "Envoi…" } as Record<string, string>,
    },
    es: {
        logTitle: "Novedades", logSub: "Últimos cambios en Realistic EMS", latest: "Nuevo", ok: "OK",
        older: "Las versiones anteriores están en GitHub.", releases: "Versiones",
        kinds: { new: "Nuevo", fixed: "Corregido", removed: "Eliminado" },
        bugTitle: "¿Has encontrado un error?", bugSub: "Envía un informe directamente desde el juego o abre una incidencia en GitHub.",
        bug1: "Abre la página de Issues y describe lo que pasó.", bug2: "Adjunta el archivo de registro:", bug3: "Activa el registro Debug en las opciones, pulsa Exportar registro y adjunta esa carpeta.",
        open: "Abrir GitHub Issues", close: "Cerrar",
        send: "Enviar informe", notePh: "Describe lo que pasó (opcional, pero muy útil)", sending: "Enviando…", addShots: "Añadir capturas", pickTitle: "Elegir capturas",
        pickSub: `Hasta ${MAX_SHOTS}, las más recientes primero. Se envían reducidas, unos 800 px de ancho.`, done: "Listo", cancel: "Cancelar",
        noShots: "Aún no hay capturas. Haz una en el modo foto y vuelve.", loading: "Cargando…",
        noConsent: "Para enviar directamente, marca «Acepto el envío de informes» en Opciones → Realistic EMS.",
        states: { sent: "Informe enviado. ¡Gracias!", failed: "Error al enviar. Revisa tu conexión o usa GitHub.", cancelled: "No enviado.", noconsent: "Falta el consentimiento: ver Opciones → Realistic EMS.", sending: "Enviando…" } as Record<string, string>,
    },
};

// ---- Bug report animation: a bug runs in, writes an issue (title, text, log file), a green tick closes the loop.
const clamp = (p: number) => Math.max(0, Math.min(1, p));
const EO = (p: number) => 1 - (1 - clamp(p)) ** 3;
const BUG_SVG = `<svg viewBox="0 -100 600 500" preserveAspectRatio="xMidYMid meet">
<rect class="ncard" x="210" y="34" width="360" height="232" rx="24" fill="#131c2b" stroke="#2a374d" stroke-width="3"/>
<circle class="o" cx="248" cy="78" r="14" fill="none" stroke="#4ade80" stroke-width="5" transform="rotate(-90 248 78)"/><circle class="od" cx="248" cy="78" r="4" fill="#4ade80"/>
<path class="l l1" d="M278 78H520" stroke="#e8eef7" stroke-width="10" stroke-linecap="round" fill="none"/>
<path class="l l2" d="M238 128H540" stroke="#3a465c" stroke-width="8" stroke-linecap="round" fill="none"/>
<path class="l l3" d="M238 156H500" stroke="#3a465c" stroke-width="8" stroke-linecap="round" fill="none"/>
<path class="l l4" d="M238 184H460" stroke="#3a465c" stroke-width="8" stroke-linecap="round" fill="none"/>
<rect class="lchip" x="238" y="212" width="210" height="34" rx="17" fill="#182131" stroke="#3ea6ff" stroke-width="2"/>
<text class="lchip" x="343" y="235" text-anchor="middle" font-size="16" fill="#8fa0b8">RealisticEMS.log</text>
<circle class="ok" cx="530" cy="228" r="22" fill="none" stroke="#4ade80" stroke-width="5" stroke-linecap="round" transform="rotate(-90 530 228)"/>
<path class="tick" d="M519 228l8 8 15-17" fill="none" stroke="#4ade80" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/>
<g class="bug">
<g class="lg"><path d="M-14 -14L-8 -34" /><path d="M0 -14L6 -34" /><path d="M14 -14L20 -34" /><path d="M-14 14L-8 34" /><path d="M0 14L6 34" /><path d="M14 14L20 34" /></g>
<path d="M36 -6L54 -22M36 6L54 22" stroke="#7a1f1f" stroke-width="4" stroke-linecap="round" fill="none"/>
<ellipse rx="30" ry="22" fill="#ff5d5d"/><circle cx="34" r="12" fill="#c43b3b"/>
<circle cx="-8" cy="-8" r="5" fill="#8f2323"/><circle cx="6" cy="6" r="5" fill="#8f2323"/><circle cx="-14" cy="8" r="4" fill="#8f2323"/>
<circle cx="39" cy="-5" r="2.6" fill="#fff"/><circle cx="39" cy="5" r="2.6" fill="#fff"/>
</g></svg>`;

function mountBug(root: HTMLElement) {
    root.innerHTML = BUG_SVG;
    const q = (s: string) => root.querySelector(s) as SVGElement;
    const lines: [SVGElement, number, number][] = [[q(".l1"), 242, 1.9], [q(".l2"), 302, 2.4], [q(".l3"), 262, 2.8], [q(".l4"), 222, 3.2]];
    const legs = Array.from(root.querySelectorAll(".lg path")) as SVGElement[];
    legs.forEach(l => { l.setAttribute("stroke", "#7a1f1f"); l.setAttribute("stroke-width", "5"); l.setAttribute("stroke-linecap", "round"); l.setAttribute("fill", "none"); });
    const draw = (el: SVGElement, len: number, p: number) => {
        el.setAttribute("stroke-dasharray", `${p * len} ${len}`);
        el.setAttribute("opacity", p > 0 ? "1" : "0");
    };
    const card = q(".ncard"), bug = q(".bug"), o = q(".o"), od = q(".od"), ok = q(".ok"), tick = q(".tick");
    const chips = Array.from(root.querySelectorAll(".lchip"));
    const t0 = performance.now();
    let raf = 0, settled = false;
    const frame = () => {
        const t = (performance.now() - t0) / 1000;
        const walking = t < 1.5;
        const x = -60 + 170 * EO((t - 0.1) / 1.4);
        const y = 150 - (t > 1.6 ? Math.abs(Math.sin((t - 1.6) * 2.2)) * 8 : Math.sin(t * 14) * 2);
        bug.setAttribute("transform", `translate(${x.toFixed(1)} ${y.toFixed(1)})`);
        legs.forEach((l, i) => l.setAttribute("transform", `translate(${(Math.sin(t * (walking ? 20 : 4) + i * 1.6) * (walking ? 4 : 1.2)).toFixed(2)} 0)`));
        if (!settled) { // everything but the idle bug reaches its end state by 5.15 s; one pass past that, then idle
            settled = t >= 5.2;
            card.setAttribute("opacity", String(clamp(t / 0.4)));
            draw(o, 88, clamp((t - 1.5) / 0.5));
            od.setAttribute("opacity", t > 1.9 ? "1" : "0");
            lines.forEach(([el, len, at]) => draw(el, len, clamp((t - at) / 0.5)));
            chips.forEach(c => c.setAttribute("opacity", String(clamp((t - 3.7) / 0.4))));
            draw(ok, 138, clamp((t - 4.3) / 0.5));
            draw(tick, 40, clamp((t - 4.8) / 0.35));
        }
        raf = requestAnimationFrame(frame);
    };
    frame();
    return () => { cancelAnimationFrame(raf); root.innerHTML = ""; };
}

const BugAnim = () => {
    const ref = useRef<HTMLDivElement>(null);
    useEffect(() => (ref.current ? mountBug(ref.current) : undefined), []);
    return <div className="bugstage" ref={ref} />;
};

// M3 full-screen dialog inside the card: thumbnails 3 per row, tap to toggle (max MAX_SHOTS), check badge on picked ones.
const ShotPicker = ({ T, initial, onDone, onCancel }: { T: typeof TXT.en; initial: string[]; onDone: (p: string[]) => void; onCancel: () => void }) => {
    const shots: Shot[] = JSON.parse(useValue(shots$) || "[]");
    const [draft, setDraft] = useState<string[]>(initial);
    const toggle = (n: string) => setDraft(d => d.includes(n) ? d.filter(x => x !== n) : d.length < MAX_SHOTS ? [...d, n] : d);
    return (
        <div className="sp-picker">
            <div className="sp-head">
                <div>
                    <h2>{T.pickTitle}</h2>
                    <p className="sub">{T.pickSub}</p>
                </div>
                <span className="sp-count">{draft.length}/{MAX_SHOTS}</span>
            </div>
            <div className="sp-grid">
                {shots.length === 0 && <div className="sp-empty">{T.noShots}</div>}
                {shots.map(s => {
                    const on = draft.includes(s.name);
                    const full = !on && draft.length >= MAX_SHOTS;
                    return (
                        <button key={s.name} className={`sp-shot${on ? " sel" : ""}${full ? " full" : ""}`} onClick={() => toggle(s.name)}>
                            <div className="sp-img">
                                {s.url ? <img src={s.url} /> : <span className="sp-load">{T.loading}</span>}
                                {on && <i className="sp-badge">{draft.indexOf(s.name) + 1}</i>}
                            </div>
                            <span className="sp-time">{s.time}</span>
                        </button>
                    );
                })}
            </div>
            <div className="nav">
                <button id="back" onClick={onCancel}>{T.cancel}</button>
                <button className="go" onClick={() => onDone(draft)}>{T.done}</button>
            </div>
        </div>
    );
};

export const EmsNews = () => {
    const open = useValue(news$);
    const bug = useValue(newsBug$);
    const lang = useLang();
    const [page, setPage] = useState(0);
    const [picking, setPicking] = useState(false);
    const [picked, setPicked] = useState<string[]>([]);
    const [note, setNote] = useState("");
    let dark = false; // follows the main panel's dark-mode toggle
    try { dark = localStorage.getItem("realisticEMS.dark") === "1"; } catch { /* ignore */ }
    const canSend = useValue(canSend$);
    const reportState = useValue(reportState$);
    const shots: Shot[] = JSON.parse(useValue(shots$) || "[]");
    useEffect(() => { if (open) { setPage(bug ? 1 : 0); setPicking(false); } }, [open]);
    useEffect(() => { if (open && page === 1) trigger("realisticEMS", "listShots"); }, [open, page]); // refreshes consent + list
    useEffect(() => { if (reportState === "sent") { setPicked([]); setNote(""); } }, [reportState]);
    if (!open) return null;
    const T = pick(lang, TXT);
    const close = () => trigger("realisticEMS", "closeNews");
    return (
        <div className={"ems-intro ems-news" + (dark ? " dark" : "")}>
            <div className="card">
                <div className="top welcome">
                    <div className="head">
                        <h2>{page === 0 ? T.logTitle : T.bugTitle}</h2>
                        <p className="sub">{page === 0 ? T.logSub : T.bugSub}</p>
                    </div>
                </div>
                {page === 0 ? (
                    <div className="nbody">
                        {LOG.map((e, n) => (
                            <div className="entry" key={e.v}>
                                <div className="ver">{e.v}{n === 0 && <span className="tagnew">{T.latest}</span>}</div>
                                {pick(lang, e).map(s => (
                                    <div key={s.kind}>
                                        <div className={"sec " + s.kind}>{T.kinds[s.kind]}</div>
                                        {s.items.map(t => <div className="li" key={t}><i /><span>{t}</span></div>)}
                                    </div>
                                ))}
                            </div>
                        ))}
                        <div className="older">
                            <span>{T.older}</span>
                            <div style={{ display: "flex", flexDirection: "row" }}>
                                <button className="chip" onClick={() => trigger("realisticEMS", "openReleases")}>{T.releases}</button>
                                <button className="chip" style={{ marginLeft: "8rem" }} onClick={() => trigger("realisticEMS", "openDiscord")}>Discord</button>
                            </div>
                        </div>
                    </div>
                ) : (
                    <>
                        <BugAnim />
                        <div className="bugtext">
                            <div>{T.bug1}</div>
                            <div>{T.bug2}</div>
                            <div className="file">Logs/RealisticEMS.log</div>
                            <div>{T.bug3}</div>
                            <div className="url">github.com/BrickCraftLP/Realistic-EMS-CS2/issues</div>
                        </div>
                        <div className="sp-strip">
                            {picked.map(n => {
                                const s = shots.find(x => x.name === n);
                                return (
                                    <button key={n} className="sp-mini" title={n} onClick={() => setPicked(picked.filter(x => x !== n))}>
                                        {s && s.url ? <img src={s.url} /> : null}
                                        <i className="sp-x">×</i>
                                    </button>
                                );
                            })}
                            <button className="sp-add" disabled={!canSend} onClick={() => setPicking(true)}>
                                <span className="sp-plus">+</span>{T.addShots}
                            </button>
                        </div>
                        <textarea className="bugnote" value={note} maxLength={1500} placeholder={T.notePh}
                            onChange={e => setNote(e.target.value)} />
                        <div className={`sp-hint${reportState === "failed" || reportState === "noconsent" ? " err" : ""}`}>
                            {!canSend ? T.noConsent : T.states[reportState] || ""}
                        </div>
                    </>
                )}
                <div className="nav">
                    {page === 0
                        ? <button className="go" onClick={() => setPage(1)}>{T.ok}</button>
                        : <>
                            <button className="go" disabled={!canSend || reportState === "sending"}
                                onClick={() => trigger("realisticEMS", "sendReport", picked.join("|") + String.fromCharCode(10) + note)}>
                                {reportState === "sending" ? T.sending : T.send}
                            </button>
                            <button className="ghost" onClick={() => trigger("realisticEMS", "openIssues")}>GitHub</button>
                            <button className="ghost" onClick={() => trigger("realisticEMS", "openBugDiscord")}>Discord</button>
                            <button className="ghost" onClick={close}>{T.close}</button>
                        </>}
                </div>
                {picking && <ShotPicker T={T} initial={picked}
                    onDone={p => { setPicked(p); setPicking(false); }} onCancel={() => setPicking(false)} />}
                <div className="dots"><i className="on" /><i className={page === 1 ? "on" : ""} /></div>
            </div>
        </div>
    );
};
