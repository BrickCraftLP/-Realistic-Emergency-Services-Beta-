// "What's new" screen: page 1 = last changelog, page 2 = "Join the Discord": bug reports and suggestions go through tickets, plus feature votes and sneak peeks.
// Opened by DispatchUISystem (binding realisticEMS.news) after the setup screen or once per version; closing sends closeNews.
// Same window as the setup screen (styles come from intro.scss). Gameface: no CSS grid/gap/variables, SVG animated through attributes.
import { useEffect, useState } from "react";
import { store } from "./store";
import { bindValue, trigger, useValue } from "cs2/api";
import { pick, useLang } from "./i18n";
import { useWardsOn } from "./wards-link";
import "./intro.scss";
import "./news.scss";

const news$ = bindValue<boolean>("realisticEMS", "news", false);
const newsBug$ = bindValue<boolean>("realisticEMS", "newsBug", false);

type Section = { kind: "new" | "fixed" | "removed"; items: string[] };
type Entry = { v: string; en: Section[]; de: Section[]; fr?: Section[]; es?: Section[] };

// Newest first. Only the latest is shown; back to 1 with the next version.
// Keep only the latest here; older ones live on the GitHub releases page. When adding a version, also bump Mod.Version (Mod.cs).
const LOG: Entry[] = ([
    {
        v: "26.0.9b",
        en: [
            { kind: "new", items: [
                "Emergency corridor: choose V1 or the new V2 (beta) under Settings › Driving. V2 is a big improvement, especially in cities.",
                "Corridor V2: on roads with several lanes, vehicles with lights on keep to the left lane and cars change to the right. In dense traffic the normal corridor forms.",
                "Corridor V2: a free bus lane is used instead of opening a corridor.",
                "Corridor V2: faster past queues, up to 140 km/h on highways. If everyone wants the same exit, the vehicle drives past the queue and cuts in late.",
                "Corridor V2: roundabouts keep flowing. Cars only enter when their exit has room.",
                "New City tool, next to the district tool: ambulances stay in their city unless a special clinic is needed or the cities share. Patients go to a hospital in the city of the call if possible. Click a city's name for statistics, sharing, reserve, partners and color.",
                "Cities can share hospitals with each other, and every city has its own color.",
                "Ambulance: new color schemes for each station.",
                "Ambulance: the crew finds out on scene how bad it really is. Treatment time follows that, and the call shows whether the response target was met.",
                "Police: patrol routes have their own number of cars at night, a patrol style and a color, and can be duplicated. Drawing shows a preview, with undo and redo.",
                "Closed streets: buses skip closed stops, trams turn around before the closure where the track allows it.",
                "Dashboard: new widgets for wards, hospital intake and research points.",
                "Hospitals: ward planning and skill tree (beta). Off by default; turn it on here, in the setup or under Settings › Dispatch.",
                "Hospitals: draw wards floor by floor on the new Wards page. The drawn beds are the hospital's capacity.",
                "Hospitals: skill tree. Completed calls earn research points that unlock specialist wards.",
                "Hospitals: ambulances take burns, births, children and severe cases to a hospital with the matching ward.",
                "Hospitals: every ward has an ambulance share. When it is used up, ambulances go elsewhere; walk-ins still get in.",
                "Hospitals: the emergency units decide who a hospital treats. An accident unit takes injured, a medical unit sick, A&E everyone. Shared beds are split by unit tiles.",
                "Hospitals: new Children's emergency for sick children; injured children also need an accident unit. Children preset in easy mode.",
                "Hospitals: every ward has its own look, with corridors, doors and a lift between the rooms.",
                "Hospital types fill the whole building when you apply one.",
                "Children's hospitals only take children and teens, trauma hospitals none. \"Take children\" can be switched off per hospital. Walk-ins follow the same rules.",
                "Hospital beds: new balanced numbers, about 60 for a hospital and 20 for a clinic. Your old bed setting is reset to 100 %. If hospitals run full, raise it under Settings › Dispatch.",
            ] },
            { kind: "fixed", items: [
                "Ambulances get stuck at their own station far less often. They queue at the exit instead of stopping there.",
                "Ambulances still driving to a call are no longer sent home after 60 game minutes.",
                "Parking: units stand straight on the sidewalk and drive to their spot instead of jumping. Tram tracks and hospital entrances stay clear.",
                "Trams no longer disappear while waiting behind a unit at its call.",
                "No more ambulance calls from inside hospitals, ambulance stations and fire stations.",
                "Performance: the emergency corridor uses far less memory, with fewer stutters.",
                "Ambulances on the way to a call always drive with blue lights.",
                "Ambulances with a patient on board show \"Transporting\" instead of \"Returning\".",
            ] },
            { kind: "removed", items: [
                "The options for lane changes and for overtaking on the oncoming lane. Both are now always on.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Rettungsgasse: Wähle unter Einstellungen › Fahrverhalten zwischen V1 und der neuen V2 (Beta). V2 ist deutlich besser, vor allem in der Stadt.",
                "Rettungsgasse V2: Auf Straßen mit mehreren Spuren bleiben Fahrzeuge mit Blaulicht links und die Autos wechseln nach rechts. Bei dichtem Verkehr bildet sich die normale Gasse.",
                "Rettungsgasse V2: Eine freie Busspur wird genutzt, statt eine Gasse zu bilden.",
                "Rettungsgasse V2: schneller an Staus vorbei, bis 140 km/h auf Autobahnen. Wollen alle zur selben Ausfahrt, fährt das Fahrzeug an der Schlange vorbei und ordnet sich spät ein.",
                "Rettungsgasse V2: Kreisverkehre bleiben in Bewegung. Autos fahren nur ein, wenn an ihrer Ausfahrt Platz ist.",
                "Neues Stadt-Werkzeug neben dem Bezirks-Werkzeug: RTW bleiben in ihrer Stadt, außer eine Spezialklinik wird gebraucht oder die Städte teilen. Patienten kommen möglichst in ein Spital in der Stadt des Einsatzes. Klick auf den Namen für Statistik, Teilen, Reserve, Partner und Farbe.",
                "Städte können Krankenhäuser miteinander teilen, und jede Stadt hat ihre eigene Farbe.",
                "Rettung: neue Farbschemata für jede Wache.",
                "Rettung: Erst vor Ort zeigt sich, wie ernst es wirklich ist. Danach richtet sich die Versorgungszeit, und der Einsatz zeigt, ob die Hilfsfrist eingehalten wurde.",
                "Polizei: Streifenrouten haben eine eigene Wagenzahl für die Nacht, einen Fahrstil und eine Farbe und lassen sich duplizieren. Beim Zeichnen gibt es eine Vorschau, Rückgängig und Wiederholen.",
                "Gesperrte Straßen: Busse lassen gesperrte Haltestellen aus, Trams wenden vor der Sperre, wo es die Gleise erlauben.",
                "Dashboard: neue Widgets für Stationen, Krankenhausaufnahme und Forschungspunkte.",
                "Krankenhäuser: Stationsplanung und Skill-Baum (Beta). Standardmäßig aus; einschalten kannst du sie hier, im Setup oder unter Einstellungen › Disposition.",
                "Krankenhäuser: Zeichne auf der neuen Seite Stationen jedes Stockwerk. Die gezeichneten Betten sind die Kapazität.",
                "Krankenhäuser: Skill-Baum. Abgeschlossene Einsätze bringen Forschungspunkte, die Spezialstationen freischalten.",
                "Krankenhäuser: RTW bringen Verbrennungen, Geburten, Kinder und schwere Fälle in ein Haus mit passender Station.",
                "Krankenhäuser: Jede Station hat einen Rettungsdienst-Anteil. Ist er belegt, fahren RTW woanders hin; Selbstkommer werden weiter aufgenommen.",
                "Krankenhäuser: Die Notaufnahme-Einheiten bestimmen, wen ein Haus behandelt. Unfall-Einheit nimmt Verletzte, internistische Einheit Kranke, ZNA alle. Gemeinsame Betten werden nach Kacheln aufgeteilt.",
                "Krankenhäuser: Neue Kindernotaufnahme für kranke Kinder; verletzte Kinder brauchen zusätzlich eine Unfall-Einheit. Kinder-Vorlage im einfachen Modus.",
                "Krankenhäuser: Jede Station sieht anders aus, mit Fluren, Türen und Aufzug zwischen den Räumen.",
                "Krankenhaustypen füllen beim Anwenden das ganze Gebäude.",
                "Kinderkrankenhäuser nehmen nur Kinder und Jugendliche, Traumakliniken keine. „Kinder aufnehmen“ lässt sich je Krankenhaus abschalten. Selbstkommer folgen denselben Regeln.",
                "Krankenhausbetten: neue ausgewogene Zahlen, etwa 60 pro Krankenhaus und 20 pro Klinik. Deine alte Einstellung wird auf 100 % zurückgesetzt. Sind die Häuser voll, erhöhe sie unter Einstellungen › Disposition.",
            ] },
            { kind: "fixed", items: [
                "RTW bleiben viel seltener an der eigenen Wache stecken. Sie reihen sich an der Ausfahrt ein, statt dort stehen zu bleiben.",
                "RTW, die noch zum Einsatz fahren, werden nicht mehr nach 60 Spielminuten heimgeschickt.",
                "Parken: Einheiten stehen gerade auf dem Gehsteig und fahren zu ihrem Platz, statt zu springen. Tramgleise und Krankenhauseinfahrten bleiben frei.",
                "Trams verschwinden nicht mehr, während sie hinter einer Einheit im Einsatz warten.",
                "Keine Rettungseinsätze mehr in Krankenhäusern, Rettungs- und Feuerwachen.",
                "Leistung: Die Rettungsgasse braucht viel weniger Speicher und ruckelt weniger.",
                "RTW auf dem Weg zum Einsatz fahren immer mit Blaulicht.",
                "RTW mit Patient an Bord zeigen „Transport“ statt „Rückfahrt“.",
            ] },
            { kind: "removed", items: [
                "Die Optionen für Spurwechsel und für das Überholen auf der Gegenspur. Beides ist jetzt immer an.",
            ] },
        ],
        fr: [
            { kind: "new", items: [
                "Couloir de secours : choisissez V1 ou la nouvelle V2 (bêta) dans Réglages › Conduite. La V2 est bien meilleure, surtout en ville.",
                "Couloir V2 : sur les routes à plusieurs voies, les véhicules avec gyrophares restent à gauche et les voitures passent à droite. Si la circulation est dense, le couloir normal se forme.",
                "Couloir V2 : une voie de bus libre est utilisée au lieu d'ouvrir un couloir.",
                "Couloir V2 : plus rapide le long des files, jusqu'à 140 km/h sur autoroute. Si tout le monde prend la même sortie, le véhicule longe la file et se rabat tard.",
                "Couloir V2 : les ronds-points restent fluides. Les voitures n'entrent que si leur sortie est dégagée.",
                "Nouvel outil Ville, à côté de l'outil district : les ambulances restent dans leur ville, sauf si une clinique spécialisée est nécessaire ou si les villes partagent. Les patients vont si possible dans un hôpital de la ville de l'appel. Cliquez sur le nom pour les statistiques, le partage, la réserve, les partenaires et la couleur.",
                "Les villes peuvent partager leurs hôpitaux, et chaque ville a sa propre couleur.",
                "Ambulance : nouvelles couleurs au choix pour chaque station.",
                "Ambulance : l'équipage découvre sur place la gravité réelle. La durée des soins en dépend, et l'appel indique si le délai d'intervention a été tenu.",
                "Police : les patrouilles ont leur propre nombre de voitures la nuit, un style et une couleur, et peuvent être dupliquées. Le tracé affiche un aperçu, avec annuler et rétablir.",
                "Rues fermées : les bus sautent les arrêts fermés, les trams font demi-tour avant la fermeture si les voies le permettent.",
                "Tableau de bord : nouveaux widgets pour les services, l'admission des hôpitaux et les points de recherche.",
                "Hôpitaux : planification des services et arbre de compétences (bêta). Désactivés par défaut ; activez-les ici, dans la configuration ou dans Réglages › Régulation.",
                "Hôpitaux : dessinez les services étage par étage sur la nouvelle page. Les lits dessinés sont la capacité.",
                "Hôpitaux : arbre de compétences. Les interventions terminées rapportent des points de recherche qui débloquent des services spécialisés.",
                "Hôpitaux : les ambulances emmènent brûlés, accouchements, enfants et cas graves vers un hôpital doté du service adapté.",
                "Hôpitaux : chaque service a une part ambulances. Une fois pleine, les ambulances vont ailleurs ; les patients venus seuls sont toujours admis.",
                "Hôpitaux : les unités d'urgence décident qui l'hôpital soigne. L'unité accidents prend les blessés, l'unité médicale les malades, les urgences tout le monde. Les lits partagés sont répartis selon les cases.",
                "Hôpitaux : nouvelles urgences pédiatriques pour les enfants malades ; les enfants blessés ont aussi besoin d'une unité accidents. Modèle Enfants en mode simple.",
                "Hôpitaux : chaque service a son propre aspect, avec couloirs, portes et ascenseur entre les salles.",
                "Les types d'hôpital remplissent tout le bâtiment.",
                "Les hôpitaux pour enfants n'acceptent que les enfants et adolescents, les centres de traumatologie aucun. L'accueil des enfants peut être désactivé par hôpital. Les patients venus seuls suivent les mêmes règles.",
                "Lits d'hôpital : nouveaux chiffres équilibrés, environ 60 par hôpital et 20 par clinique. Votre ancien réglage repasse à 100 %. Si les hôpitaux sont pleins, augmentez-le dans Réglages › Régulation.",
            ] },
            { kind: "fixed", items: [
                "Les ambulances restent bien moins souvent bloquées à leur propre station. Elles font la queue à la sortie au lieu de s'y arrêter.",
                "Les ambulances encore en route ne sont plus renvoyées après 60 minutes de jeu.",
                "Stationnement : les unités se garent droit sur le trottoir et y roulent au lieu de sauter. Les voies de tram et les entrées d'hôpital restent libres.",
                "Les trams ne disparaissent plus en attendant derrière une unité en intervention.",
                "Plus d'appels d'ambulance depuis l'intérieur des hôpitaux, des stations d'ambulances et des casernes.",
                "Performances : le couloir de secours utilise bien moins de mémoire, avec moins de saccades.",
                "Les ambulances en route vers une intervention roulent toujours avec les gyrophares.",
                "Les ambulances avec un patient à bord affichent le transport au lieu du retour.",
            ] },
            { kind: "removed", items: [
                "Les options de changement de voie et de dépassement sur la voie opposée. Les deux sont désormais toujours actives.",
            ] },
        ],
        es: [
            { kind: "new", items: [
                "Corredor de emergencia: elige V1 o la nueva V2 (beta) en Ajustes › Conducción. La V2 mejora mucho, sobre todo en la ciudad.",
                "Corredor V2: en calles de varios carriles, los vehículos con luces van por la izquierda y los coches se pasan a la derecha. Con tráfico denso se forma el corredor normal.",
                "Corredor V2: si hay un carril bus libre, se usa en lugar de abrir un corredor.",
                "Corredor V2: más rápido junto a las colas, hasta 140 km/h en autopista. Si todos quieren la misma salida, el vehículo adelanta la cola y se incorpora al final.",
                "Corredor V2: las rotondas siguen fluyendo. Los coches solo entran si su salida tiene sitio.",
                "Nueva herramienta Ciudad, junto a la de distritos: las ambulancias se quedan en su ciudad salvo que se necesite una clínica especial o las ciudades compartan. Los pacientes van, si es posible, a un hospital de la ciudad del aviso. Haz clic en el nombre para ver estadísticas, compartir, reserva, socios y color.",
                "Las ciudades pueden compartir hospitales, y cada ciudad tiene su propio color.",
                "Ambulancia: nuevos esquemas de color para cada base.",
                "Ambulancia: la gravedad real se conoce en el lugar. El tiempo de atención depende de ella, y el aviso muestra si se cumplió el tiempo de respuesta.",
                "Policía: las rutas de patrulla tienen su propio número de coches de noche, un estilo y un color, y se pueden duplicar. Al dibujar hay vista previa, deshacer y rehacer.",
                "Calles cortadas: los autobuses se saltan las paradas cerradas y los tranvías dan la vuelta antes del corte donde las vías lo permiten.",
                "Panel: nuevos widgets para unidades, admisión de hospitales y puntos de investigación.",
                "Hospitales: planificación de unidades y árbol de habilidades (beta). Desactivados por defecto; actívalos aquí, en la configuración inicial o en Ajustes › Despacho.",
                "Hospitales: dibuja las unidades planta a planta en la nueva página. Las camas dibujadas son la capacidad.",
                "Hospitales: árbol de habilidades. Los avisos completados dan puntos de investigación que desbloquean unidades especializadas.",
                "Hospitales: las ambulancias llevan quemados, partos, niños y casos graves a un hospital con la unidad adecuada.",
                "Hospitales: cada unidad tiene una parte para ambulancias. Cuando se llena, las ambulancias van a otro sitio; quien llega por su cuenta sigue entrando.",
                "Hospitales: las unidades de urgencias deciden a quién trata el hospital. La unidad de accidentes atiende heridos, la médica enfermos, urgencias a todos. Las camas compartidas se reparten por casillas.",
                "Hospitales: nuevas urgencias pediátricas para niños enfermos; los niños heridos necesitan además una unidad de accidentes. Plantilla Niños en modo fácil.",
                "Hospitales: cada unidad tiene su propio aspecto, con pasillos, puertas y ascensor entre las salas.",
                "Los tipos de hospital llenan todo el edificio.",
                "Los hospitales infantiles solo atienden a niños y adolescentes, los de trauma a ninguno. Admitir niños se puede desactivar en cada hospital. Quien llega por su cuenta sigue las mismas reglas.",
                "Camas de hospital: nuevas cifras equilibradas, unas 60 por hospital y 20 por clínica. Tu ajuste anterior vuelve al 100 %. Si los hospitales se llenan, súbelo en Ajustes › Despacho.",
            ] },
            { kind: "fixed", items: [
                "Las ambulancias se quedan atascadas en su propia base mucho menos. Hacen cola en la salida en vez de pararse allí.",
                "Las ambulancias que aún van de camino ya no vuelven a la base tras 60 minutos de juego.",
                "Aparcamiento: las unidades quedan rectas en la acera y conducen hasta su sitio en vez de saltar. Las vías del tranvía y las entradas de los hospitales quedan libres.",
                "Los tranvías ya no desaparecen mientras esperan detrás de una unidad en un aviso.",
                "Ya no hay avisos de ambulancia desde dentro de hospitales, bases de ambulancias y parques de bomberos.",
                "Rendimiento: el corredor de emergencia usa mucha menos memoria y hay menos tirones.",
                "Las ambulancias de camino a un aviso siempre llevan las luces encendidas.",
                "Las ambulancias con un paciente a bordo muestran el traslado en lugar del regreso.",
            ] },
            { kind: "removed", items: [
                "Las opciones de cambio de carril y de adelantar por el carril contrario. Ahora ambas están siempre activas.",
            ] },
        ],
    },
    {
        v: "26.0.7-1b",
        en: [
            { kind: "new", items: [
                "Ambulance: calls follow the clock. More traffic accidents in rush hour, more sick people in the morning and evening, more assaults on weekend nights.",
                "Ambulance: Call times page. Draw how many calls each type gets per hour, weekdays and weekends apart; Advanced shows all 32 call codes. Above 100 % extra calls happen, extra traffic calls are real crashes.",
                "Ambulance: everyone in a crashed car is a patient and gets an ambulance.",
                "Ambulance, and every unit heading to a traffic accident: stuck within 100 m of the call, or facing a detour around one-way streets, it drives the last stretch against the direction.",
                "Fire: engines use the emergency corridor like ambulances and police.",
                "Police: draw patrol routes like a bus line, with check stops. A map overlay shows crime hotspots while you plan.",
                "Police: manhunt for escaped criminals. Set the chance they are found, the search time and the cars sent.",
                "Driving: pedestrians wait at crossings for vehicles with lights on. Emergency vehicles pass jams on a tram track beside the road.",
                "Interface: new home screen with Ambulance, Fire and Police apps, each with its own dashboard.",
                "Interface: fire response rules. Engines, ambulances and street closure per alarm level.",
                "Interface: call archive. The last 500 finished calls are kept with the city and can be searched.",
                "Interface: built-in wiki for every option and a guided tour.",
                "Performance: the panel updates on a timer, not every frame; almost not at all while paused or while you build roads. Map markers only redraw when a vehicle moves.",
                "Languages: Russian.",
                "Thanks to Arthaix for the Russian translation.",
            ] },
            { kind: "fixed", items: [
                "Police: the patrol route window now sits on the right, can be dragged by its title and collapsed, so it no longer covers the map.",
                "Hospital capacity counts building upgrades. Small clinics no longer show 2000 %.",
                "Call numbers stay on the patient during transport and disappear when the call ends.",
                "Tutorial, dark mode, theme and home layout are kept after a restart.",
            ] },
            { kind: "removed", items: [
                "3D Pro map: too heavy for the game.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Rettung: Einsätze folgen der Uhrzeit. Mehr Verkehrsunfälle im Berufsverkehr, mehr Kranke am Morgen und Abend, mehr Tätlichkeiten in Wochenendnächten.",
                "Rettung: Seite Einsatzzeiten. Zeichne, wie viele Einsätze jede Art pro Stunde bekommt, Werktage und Wochenende getrennt; Erweitert zeigt alle 32 Einsatzcodes. Über 100 % gibt es zusätzliche Einsätze, zusätzliche Verkehrseinsätze sind echte Unfälle.",
                "Rettung: Alle Insassen eines Unfallautos sind Patienten und bekommen einen RTW.",
                "Rettung und jedes Fahrzeug zu einem Verkehrsunfall: Steckt es bis 100 m vor dem Einsatzort fest oder müsste er um Einbahnstraßen herumfahren, fährt es das letzte Stück gegen die Fahrtrichtung.",
                "Feuerwehr: Löschfahrzeuge fahren durch die Rettungsgasse wie RTW und Polizei.",
                "Polizei: Streifenrouten wie eine Buslinie zeichnen, mit Kontrollpunkten. Beim Planen zeigt eine Karte die Kriminalitäts-Hotspots.",
                "Polizei: Fahndung nach geflohenen Tätern. Einstellbar sind Fundchance, Suchdauer und entsandte Streifen.",
                "Fahren: Fußgänger warten an Übergängen auf Fahrzeuge mit Blaulicht. Einsatzfahrzeuge überholen Staus auf dem Gleis daneben.",
                "Oberfläche: neuer Startbildschirm mit Apps für Rettung, Feuerwehr und Polizei, jede mit eigenem Dashboard.",
                "Oberfläche: Alarm- und Ausrückeordnung. Fahrzeuge, RTW und Straßensperre je Alarmstufe.",
                "Oberfläche: Einsatzarchiv. Die letzten 500 Einsätze werden mit der Stadt gespeichert und sind durchsuchbar.",
                "Oberfläche: eingebautes Wiki zu jeder Option und eine geführte Tour.",
                "Leistung: Das Panel aktualisiert nach Zeit statt jedes Frame, in der Pause und beim Straßenbau kaum noch. Kartenmarker zeichnen nur neu, wenn sich ein Fahrzeug bewegt.",
                "Sprachen: Russisch.",
                "Danke an Arthaix für die russische Übersetzung.",
            ] },
            { kind: "fixed", items: [
                "Polizei: Das Fenster für Streifenrouten steht jetzt rechts, lässt sich am Titel verschieben und einklappen und verdeckt die Karte nicht mehr.",
                "Krankenhausbetten zählen Ausbauten mit. Kleine Kliniken zeigen keine 2000 % mehr.",
                "Einsatznummern bleiben während des Transports beim Patienten und verschwinden, wenn der Einsatz endet.",
                "Tour, Dunkelmodus, Farbschema und Startbildschirm bleiben nach einem Neustart erhalten.",
            ] },
            { kind: "removed", items: [
                "3D-Pro-Karte: zu schwer für das Spiel.",
            ] },
        ],
        fr: [
            { kind: "new", items: [
                "Ambulance : les appels suivent l'heure. Plus d'accidents de la route aux heures de pointe, plus de malades le matin et le soir, plus d'agressions les nuits de week-end.",
                "Ambulance : page Heures d'appel. Dessinez le nombre d'appels de chaque type par heure, semaine et week-end séparés ; Avancé affiche les 32 codes. Au-dessus de 100 %, des appels s'ajoutent ; les appels de circulation en plus sont de vrais accidents.",
                "Ambulance : tous les occupants d'une voiture accidentée sont des patients et reçoivent une ambulance.",
                "Ambulance : bloquée à moins de 100 m de l'intervention, ou face à un détour par des sens uniques, elle fait le dernier tronçon à contresens.",
                "Pompiers : les engins empruntent le couloir de secours comme les ambulances et la police.",
                "Police : tracez des rondes comme une ligne de bus, avec des points de contrôle. Une carte montre les points chauds de la criminalité pendant la planification.",
                "Police : chasse à l'homme pour les criminels en fuite. Réglez la chance de les trouver, la durée de recherche et les voitures envoyées.",
                "Conduite : les piétons attendent aux passages les véhicules à gyrophares. Les véhicules d'urgence dépassent les bouchons sur la voie de tram voisine.",
                "Interface : nouvel écran d'accueil avec les applis Ambulance, Pompiers et Police, chacune avec son tableau de bord.",
                "Interface : règles d'engagement incendie. Engins, ambulances et fermeture de rue par niveau d'alarme.",
                "Interface : archive des appels. Les 500 derniers appels sont gardés avec la ville et consultables.",
                "Interface : wiki intégré pour chaque option et visite guidée.",
                "Performance : le panneau se met à jour à intervalle fixe, plus à chaque image ; presque plus en pause ou pendant la construction de routes. Les marqueurs ne se redessinent que si un véhicule bouge.",
                "Langues : russe.",
                "Merci à Arthaix pour la traduction russe.",
            ] },
            { kind: "fixed", items: [
                "Police : la fenêtre des itinéraires de patrouille est à droite, se déplace par son titre et se replie, sans masquer la carte.",
                "La capacité des hôpitaux compte les extensions. Les petites cliniques n'affichent plus 2000 %.",
                "Les numéros d'appel restent sur le patient pendant le transport et disparaissent à la fin de l'appel.",
                "Visite, mode sombre, thème et écran d'accueil sont conservés après un redémarrage.",
            ] },
            { kind: "removed", items: [
                "Carte 3D Pro : trop lourde pour le jeu.",
            ] },
        ],
        es: [
            { kind: "new", items: [
                "Ambulancia: los avisos siguen la hora. Más accidentes de tráfico en hora punta, más enfermos por la mañana y por la tarde, más agresiones en las noches de fin de semana.",
                "Ambulancia: página Horas de avisos. Dibuja cuántos avisos recibe cada tipo por hora, laborables y fin de semana por separado; Avanzado muestra los 32 códigos. Por encima del 100 % hay avisos extra; los avisos de tráfico extra son accidentes reales.",
                "Ambulancia: todos los ocupantes de un coche accidentado son pacientes y reciben una ambulancia.",
                "Ambulancia: atascada a menos de 100 m del aviso, o ante un rodeo por calles de sentido único, recorre el último tramo en sentido contrario.",
                "Bomberos: las autobombas usan el pasillo de emergencia como las ambulancias y la policía.",
                "Policía: dibuja rutas de patrulla como una línea de autobús, con puntos de control. Un mapa muestra los focos de delincuencia mientras planificas.",
                "Policía: búsqueda de delincuentes fugados. Ajusta la probabilidad de encontrarlos, el tiempo de búsqueda y los coches enviados.",
                "Conducción: los peatones esperan en los pasos a los vehículos con luces. Los vehículos de emergencia adelantan atascos por la vía del tranvía contigua.",
                "Interfaz: nueva pantalla de inicio con apps de Ambulancia, Bomberos y Policía, cada una con su panel.",
                "Interfaz: reglas de salida de bomberos. Autobombas, ambulancias y corte de calle por nivel de alarma.",
                "Interfaz: archivo de avisos. Los últimos 500 avisos se guardan con la ciudad y se pueden buscar.",
                "Interfaz: wiki integrada para cada opción y recorrido guiado.",
                "Rendimiento: el panel se actualiza por tiempo, no en cada fotograma; casi nada en pausa o mientras construyes carreteras. Los marcadores solo se redibujan si un vehículo se mueve.",
                "Idiomas: ruso.",
                "Gracias a Arthaix por la traducción al ruso.",
            ] },
            { kind: "fixed", items: [
                "Policía: la ventana de rutas de patrulla está a la derecha, se arrastra por el título y se contrae, sin tapar el mapa.",
                "La capacidad de los hospitales cuenta las ampliaciones. Las clínicas pequeñas ya no muestran 2000 %.",
                "Los números de aviso siguen en el paciente durante el traslado y desaparecen al terminar el aviso.",
                "El recorrido, el modo oscuro, el tema y la pantalla de inicio se conservan tras reiniciar.",
            ] },
            { kind: "removed", items: [
                "Mapa 3D Pro: demasiado pesado para el juego.",
            ] },
        ],
    },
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
] as Entry[]).slice(0, 1);

const TXT = {
    en: {
        logTitle: "What's new",
        logSub: "Latest changes in Realistic Emergency Services",
        latest: "Latest",
        ok: "OK",
        older: "Older versions are listed on GitHub.",
        releases: "Releases",
        kinds: {"new":"New","fixed":"Fixed","removed":"Removed"},
        bugTitle: "Join the Discord",
        bugSub: "Bugs, ideas and first looks, all in one place.",
        vote: "Vote on what gets built next.",
        peek: "See new features before they ship.",
        ticket: "Report a bug or send a suggestion. A ticket opens a private thread with the team.",
        attach: "Attach screenshots and the log file to your ticket:",
        file: "Logs/RealisticEMS.log",
        join: "Join the Discord",
        issues: "GitHub Issues",
        close: "Close",
        asset: "Recommended: the 2021 Volkswagen Caddy Maxi, made for this mod.",
        getAsset: "Get it",
        wards: "Try hospital wards (beta)",
        wardsSub: "Draw wards floor by floor, unlock specialists and pay for what you build. You can turn it off at any time; your plans are kept.",
        wardsAdd: "Turn on",
        wardsOn: "On. Open the Ambulance app › Wards.",
        wardsOff: "Turn off",
    },
    de: {
        logTitle: "Was ist neu",
        logSub: "Neuigkeiten in Realistic Emergency Services",
        latest: "Neu",
        ok: "OK",
        older: "Ältere Versionen findest du auf GitHub.",
        releases: "Releases",
        kinds: {"new":"Neu","fixed":"Behoben","removed":"Entfernt"},
        bugTitle: "Komm auf den Discord",
        bugSub: "Fehler, Ideen und erste Einblicke an einem Ort.",
        vote: "Stimme ab, was als Nächstes gebaut wird.",
        peek: "Sieh neue Funktionen, bevor sie erscheinen.",
        ticket: "Melde einen Fehler oder sende einen Vorschlag. Ein Ticket öffnet einen privaten Chat mit dem Team.",
        attach: "Hänge Screenshots und die Logdatei an dein Ticket:",
        file: "Logs/RealisticEMS.log",
        join: "Zum Discord",
        issues: "GitHub Issues",
        close: "Schließen",
        asset: "Empfohlen: der VW Caddy Maxi 2021, gemacht für diesen Mod.",
        getAsset: "Holen",
        wards: "Krankenhausstationen ausprobieren (Beta)",
        wardsSub: "Zeichne Stationen je Stockwerk, schalte Spezialisten frei und bezahle, was du baust. Du kannst sie jederzeit abschalten; deine Pläne bleiben erhalten.",
        wardsAdd: "Einschalten",
        wardsOn: "Eingeschaltet. Öffne die Rettungsdienst-App › Stationen.",
        wardsOff: "Ausschalten",
    },
    fr: {
        logTitle: "Nouveautés",
        logSub: "Derniers changements de Realistic Emergency Services",
        latest: "Nouveau",
        ok: "OK",
        older: "Les versions plus anciennes sont sur GitHub.",
        releases: "Versions",
        kinds: {"new":"Nouveau","fixed":"Corrigé","removed":"Retiré"},
        bugTitle: "Rejoignez le Discord",
        bugSub: "Bugs, idées et avant-premières au même endroit.",
        vote: "Votez pour la prochaine fonctionnalité.",
        peek: "Découvrez les nouveautés avant leur sortie.",
        ticket: "Signalez un bug ou envoyez une suggestion. Un ticket ouvre un fil privé avec l'équipe.",
        attach: "Joignez des captures et le fichier journal à votre ticket :",
        file: "Logs/RealisticEMS.log",
        join: "Rejoindre le Discord",
        issues: "GitHub Issues",
        close: "Fermer",
        asset: "Recommandé : le Volkswagen Caddy Maxi 2021, fait pour ce mod.",
        getAsset: "Obtenir",
        wards: "Essayer les services hospitaliers (bêta)",
        wardsSub: "Dessinez les services étage par étage, débloquez des spécialités et payez ce que vous construisez. Désactivable à tout moment ; vos plans sont conservés.",
        wardsAdd: "Activer",
        wardsOn: "Activé. Ouvrez l'app Ambulance › Services.",
        wardsOff: "Désactiver",
    },
    es: {
        logTitle: "Novedades",
        logSub: "Últimos cambios en Realistic Emergency Services",
        latest: "Nuevo",
        ok: "OK",
        older: "Las versiones anteriores están en GitHub.",
        releases: "Versiones",
        kinds: {"new":"Nuevo","fixed":"Corregido","removed":"Eliminado"},
        bugTitle: "Únete al Discord",
        bugSub: "Errores, ideas y adelantos en un solo lugar.",
        vote: "Vota qué se construye a continuación.",
        peek: "Mira las novedades antes de que salgan.",
        ticket: "Informa de un error o envía una sugerencia. Un ticket abre un hilo privado con el equipo.",
        attach: "Adjunta capturas y el archivo de registro a tu ticket:",
        file: "Logs/RealisticEMS.log",
        join: "Unirse al Discord",
        issues: "GitHub Issues",
        close: "Cerrar",
        asset: "Recomendado: el Volkswagen Caddy Maxi 2021, hecho para este mod.",
        getAsset: "Obtener",
        wards: "Prueba las unidades de hospital (beta)",
        wardsSub: "Dibuja las unidades planta a planta, desbloquea especialidades y paga lo que construyas. Puedes desactivarlo cuando quieras; tus planos se conservan.",
        wardsAdd: "Activar",
        wardsOn: "Activado. Abre la app Ambulancia › Unidades.",
        wardsOff: "Desactivar",
    },
    ru: {
        logTitle: "Что нового",
        logSub: "Последние изменения в Realistic Emergency Services",
        latest: "Новое",
        ok: "OK",
        older: "Более старые версии есть на GitHub.",
        releases: "Релизы",
        kinds: {"new":"Новое","fixed":"Исправлено","removed":"Удалено"},
        bugTitle: "Заходите в Discord",
        bugSub: "Ошибки, идеи и первые показы в одном месте.",
        vote: "Голосуйте, что сделать дальше.",
        peek: "Смотрите новые функции до выхода.",
        ticket: "Сообщите об ошибке или отправьте предложение. Тикет открывает закрытый чат с командой.",
        attach: "Приложите к тикету скриншоты и файл журнала:",
        file: "Logs/RealisticEMS.log",
        join: "Перейти в Discord",
        issues: "GitHub Issues",
        close: "Закрыть",
        asset: "Рекомендуем: Volkswagen Caddy Maxi 2021, сделан для этого мода.",
        getAsset: "Скачать",
        wards: "Попробуйте отделения больниц (бета)",
        wardsSub: "Рисуйте отделения по этажам, открывайте специализации и платите за построенное. Можно выключить в любой момент, планы сохранятся.",
        wardsAdd: "Включить",
        wardsOn: "Включено. Откройте приложение «Скорая» › Отделения.",
        wardsOff: "Выключить",
    },
};

// ---- Discord page: three channel messages slide in one after the other (vote bars grow, sneak-peek tiles pop, ticket gets answered).
const Channel = ({ name, text, children, n }: { name: string; text: string; children: any; n: number }) => (
    <div className="dcmsg" style={{ animationDelay: (0.15 + n * 0.14).toFixed(2) + "s" }}>
        <div className="dcch"><b>#</b><span>{name}</span></div>
        <div className="dctext">{text}</div>
        {children}
    </div>
);

// Changelog line; the translator's name opens their mod page. Gameface lays text nodes out as separate boxes, so the parts sit in a flex row.
const CREDIT = "Arthaix";
const Line = ({ text, n }: { text: string; n: number }) => {
    const at = text.indexOf(CREDIT);
    return (
        <div className="li" style={{ animationDelay: (n * 0.04).toFixed(2) + "s" }}>
            <i />
            {at < 0 ? <span>{text}</span> : (
                <div className="credit">
                    <div>{text.slice(0, at).trim()}</div>
                    <button className="link" onClick={() => trigger("realisticEMS", "openArthaix")}>{CREDIT}</button>
                    <div>{text.slice(at + CREDIT.length).trim()}</div>
                </div>
            )}
        </div>
    );
};

export const EmsNews = () => {
    const open = useValue(news$);
    const bug = useValue(newsBug$);
    const lang = useLang();
    const wardsOn = useWardsOn();
    const [page, setPage] = useState(0);
    let dark = false; // follows the main panel's dark-mode toggle
    try { dark = store.getItem("realisticEMS.dark") === "1"; } catch { /* ignore */ }
    useEffect(() => { if (open) setPage(bug ? 1 : 0); }, [open]);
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
                        <div className={"feat" + (wardsOn ? " on" : "")}>
                            <div className="ftext"><b>{T.wards}</b><span>{wardsOn ? T.wardsOn : T.wardsSub}</span></div>
                            <button className={"chip" + (wardsOn ? "" : " fill")} onClick={() => trigger("realisticEMS", "setSetting", "WardPlanning", wardsOn ? 0 : 1)}>{wardsOn ? T.wardsOff : T.wardsAdd}</button>
                        </div>
                        {LOG.map((e, n) => (
                            <div className="entry" key={e.v}>
                                <div className="ver"><span>{e.v}</span>{n === 0 && <span className="tagnew">{T.latest}</span>}</div>
                                {pick(lang, e).map(s => (
                                    <div key={s.kind}>
                                        <div className={"sec " + s.kind}>{T.kinds[s.kind]}</div>
                                        {s.items.map((t, i) => <Line key={t} text={t} n={i} />)}
                                    </div>
                                ))}
                            </div>
                        ))}
                        <div className="older">
                            <span>{T.asset}</span>
                            <div className="btns">
                                <button className="chip" onClick={() => trigger("realisticEMS", "openCaddy")}>{T.getAsset}</button>
                            </div>
                        </div>
                        <div className="older">
                            <span>{T.older}</span>
                            <div className="btns">
                                <button className="chip tonal" onClick={() => trigger("realisticEMS", "openReleases")}>{T.releases}</button>
                                <button className="chip" onClick={() => trigger("realisticEMS", "openDiscord")}>Discord</button>
                            </div>
                        </div>
                    </div>
                ) : (
                    <div className="dc">
                        <Channel n={0} name="feature-votes" text={T.vote}>
                            <div className="dcbars">
                                {[78, 46, 24].map((w, i) => (
                                    <div className={"dcrow" + (i === 0 ? " lead" : "")} key={w}>
                                        <div className="dcfill" style={{ width: w + "%", animationDelay: (0.55 + i * 0.12).toFixed(2) + "s" }} />
                                    </div>
                                ))}
                            </div>
                        </Channel>
                        <Channel n={1} name="sneak-peeks" text={T.peek}>
                            <div className="dcpeek">
                                {[0, 1, 2].map(i => <i key={i} style={{ animationDelay: (0.75 + i * 0.1).toFixed(2) + "s" }} />)}
                            </div>
                        </Channel>
                        <Channel n={2} name="open-a-ticket" text={T.ticket}>
                            <div className="dcticket">
                                <i className="t1" /><i className="t2" />
                                <span className="dccheck"><svg viewBox="0 0 24 24" style={{ width: "22rem", height: "22rem" }}><path d="M5 12.5l4.5 4.5L19 7.5" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round" /></svg></span>
                            </div>
                        </Channel>
                        <div className="dcnote"><span>{T.attach}</span><b>{T.file}</b></div>
                    </div>
                )}
                <div className="nav">
                    {page === 0
                        ? <button className="go" onClick={() => setPage(1)}>{T.ok}</button>
                        : <>
                            <button className="go" onClick={() => trigger("realisticEMS", "openBugDiscord")}>{T.join}</button>
                            <button className="ghost" onClick={() => trigger("realisticEMS", "openIssues")}>{T.issues}</button>
                            <button className="ghost text" onClick={close}>{T.close}</button>
                        </>}
                </div>
                <div className="dots"><i className={page === 0 ? "cur" : ""} /><i className={page === 1 ? "cur" : ""} /></div>
            </div>
        </div>
    );
};
