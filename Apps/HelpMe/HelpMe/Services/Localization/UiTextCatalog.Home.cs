// SPDX-License-Identifier: MIT
/* VBWR B
 *
 * Project: HelpMe
 * Repository: https://github.com/umbertotechnopreneur/PromptMeUp
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Modified with AI: OpenAI Codex; added this header on 2026-10-10.
 * Human guidance: Umberto Giacobbi; requested VibeWare branding.
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

namespace HelpMe.Services;

/// <summary>Provides localized terminal messages in all six supported languages.</summary>
internal static partial class UiTextCatalog
{
    #region Implementation

    /// <summary>Adds the home menu and optional desktop launcher copy in all six supported languages.</summary>
    private static void AddHomeEntries(Dictionary<string, LocalizedText> entries)
    {
        entries.Add("Home.Return", new(
            "Press Enter to return to Home.", "Premi Invio per tornare alla Home.", "Appuyez sur Entrée pour revenir à l’accueil.",
            "Drücke Enter, um zur Startseite zurückzukehren.", "Pulsa Intro para volver al inicio.", "Nhấn Enter để quay lại trang chủ."));
        entries.Add("Home.Catalog", new(
            "All CLI tasks", "Tutte le funzioni CLI", "Toutes les fonctions CLI",
            "Alle CLI-Aufgaben", "Todas las funciones CLI", "Tất cả tác vụ CLI"));
        entries.Add("Home.CatalogHint", new(
            "Search by what you want to do or by command.", "Cerca per attività o per nome del comando.", "Recherchez par tâche ou par commande.",
            "Nach Aufgabe oder Befehl suchen.", "Busca por tarea o comando.", "Tìm theo việc muốn làm hoặc tên lệnh."));
        entries.Add("Catalog.Search", new(
            "What do you want to do?", "Cosa vuoi fare?", "Que voulez-vous faire ?",
            "Was möchtest du tun?", "¿Qué quieres hacer?", "Bạn muốn làm gì?"));
        entries.Add("Catalog.Keys", new(
            "Type to search · ↑/↓ select · Enter open · Esc back", "Scrivi per cercare · ↑/↓ scegli · Invio apri · Esc indietro", "Tapez pour chercher · ↑/↓ choisir · Entrée ouvrir · Échap retour",
            "Tippen zum Suchen · ↑/↓ wählen · Enter öffnen · Esc zurück", "Escribe para buscar · ↑/↓ elegir · Intro abrir · Esc volver", "Gõ để tìm · ↑/↓ chọn · Enter mở · Esc quay lại"));
        entries.Add("Catalog.Empty", new(
            "No matching tasks. Try another word.", "Nessuna attività trovata. Prova un’altra parola.", "Aucune tâche trouvée. Essayez un autre mot.",
            "Keine Aufgabe gefunden. Anderes Wort versuchen.", "Ninguna tarea coincide. Prueba otra palabra.", "Không tìm thấy tác vụ. Hãy thử từ khác."));
        entries.Add("Catalog.Optional", new(
            "optional", "facoltativo", "facultatif",
            "optional", "opcional", "không bắt buộc"));
        entries.Add("Catalog.Ask", new(
            "Ask how to do something in the terminal", "Chiedere come fare qualcosa nel terminale", "Demander comment faire dans le terminal",
            "Fragen, wie etwas im Terminal geht", "Preguntar cómo hacer algo en la terminal", "Hỏi cách làm việc trong terminal"));
        entries.Add("Catalog.Direct", new(
            "Run a command from a request", "Eseguire un comando da una richiesta", "Exécuter une commande à partir d’une demande",
            "Befehl anhand einer Anfrage ausführen", "Ejecutar un comando desde una petición", "Chạy lệnh từ một yêu cầu"));
        entries.Add("Catalog.DiagnoseFile", new(
            "Explain an error in a log file", "Capire un errore in un file di log", "Expliquer une erreur dans un journal",
            "Fehler in einer Protokolldatei erklären", "Explicar un error en un archivo de registro", "Giải thích lỗi trong tệp nhật ký"));
        entries.Add("Catalog.Plan", new(
            "Plan a task step by step", "Pianificare un’attività passo per passo", "Planifier une tâche par étapes",
            "Aufgabe schrittweise planen", "Planificar una tarea paso a paso", "Lập kế hoạch từng bước"));
        entries.Add("Catalog.Resume", new(
            "Resume a saved plan", "Riprendere un piano salvato", "Reprendre un plan enregistré",
            "Gespeicherten Plan fortsetzen", "Reanudar un plan guardado", "Tiếp tục kế hoạch đã lưu"));
        entries.Add("Catalog.Copy", new(
            "Preview copying files", "Vedere un’anteprima della copia dei file", "Prévisualiser la copie de fichiers",
            "Kopieren von Dateien vorab ansehen", "Previsualizar la copia de archivos", "Xem trước việc sao chép tệp"));
        entries.Add("Catalog.Move", new(
            "Preview moving files", "Vedere un’anteprima dello spostamento dei file", "Prévisualiser le déplacement de fichiers",
            "Verschieben von Dateien vorab ansehen", "Previsualizar el traslado de archivos", "Xem trước việc di chuyển tệp"));
        entries.Add("Catalog.Rename", new(
            "Preview renaming files", "Rinominare file in anteprima", "Prévisualiser le renommage de fichiers",
            "Umbenennen von Dateien vorab ansehen", "Previsualizar el cambio de nombre de archivos", "Xem trước việc đổi tên tệp"));
        entries.Add("Catalog.Delete", new(
            "Preview deleting files", "Vedere quali file verrebbero cancellati", "Voir quels fichiers seraient supprimés",
            "Zu löschende Dateien vorab ansehen", "Ver qué archivos se borrarían", "Xem trước các tệp sẽ bị xóa"));
        entries.Add("Catalog.Remember", new(
            "Save a memory", "Salvare un ricordo", "Enregistrer un souvenir",
            "Erinnerung speichern", "Guardar un recuerdo", "Lưu một ghi nhớ"));
        entries.Add("Catalog.Forget", new(
            "Forget a saved memory", "Dimenticare un ricordo salvato", "Oublier un souvenir enregistré",
            "Gespeicherte Erinnerung vergessen", "Olvidar un recuerdo guardado", "Xóa một ghi nhớ đã lưu"));
        entries.Add("Catalog.Learning", new(
            "Manage learning and collected memories", "Gestire apprendimento e raccolta dei ricordi", "Gérer l’apprentissage et la collecte de souvenirs",
            "Lernen und Erinnerungserfassung verwalten", "Gestionar aprendizaje y recopilación de recuerdos", "Quản lý việc học và thu thập ghi nhớ"));
        entries.Add("Catalog.Proposals", new(
            "Review suggested memories", "Esaminare i ricordi proposti", "Examiner les souvenirs proposés",
            "Vorgeschlagene Erinnerungen prüfen", "Revisar recuerdos propuestos", "Xem lại ghi nhớ được đề xuất"));
        entries.Add("Catalog.Dream", new(
            "Review memory consolidation", "Rivedere il consolidamento della memoria", "Examiner la consolidation de la mémoire",
            "Gedächtniskonsolidierung prüfen", "Revisar la consolidación de memoria", "Xem lại việc tổng hợp ghi nhớ"));
        entries.Add("Catalog.Heartbeat", new(
            "Check memory maintenance", "Controllare la manutenzione della memoria", "Vérifier la maintenance de la mémoire",
            "Wartung des Gedächtnisses prüfen", "Comprobar el mantenimiento de la memoria", "Kiểm tra việc bảo trì ghi nhớ"));
        entries.Add("Catalog.AI", new(
            "Configure AI and credentials", "Configurare AI e credenziali", "Configurer l’IA et les identifiants",
            "KI und Zugangsdaten einrichten", "Configurar IA y credenciales", "Cấu hình AI và thông tin xác thực"));
        entries.Add("Catalog.Theme", new(
            "Change terminal colors and theme", "Cambiare colori e tema del terminale", "Changer les couleurs et le thème du terminal",
            "Terminalfarben und Design ändern", "Cambiar los colores y el tema", "Đổi màu và chủ đề terminal"));
        entries.Add("Catalog.Status", new(
            "Check application status", "Controllare lo stato dell’app", "Vérifier l’état de l’application",
            "Anwendungsstatus prüfen", "Comprobar el estado de la aplicación", "Kiểm tra trạng thái ứng dụng"));
        entries.Add("Catalog.Costs", new(
            "See how much I spent on AI", "Vedere quanto ho speso per l’AI", "Voir combien j’ai dépensé en IA",
            "Meine Ausgaben für KI ansehen", "Ver cuánto he gastado en IA", "Xem đã chi bao nhiêu cho AI"));
        entries.Add("Catalog.Test", new(
            "Test the AI connection", "Verificare la connessione AI", "Tester la connexion à l’IA",
            "KI-Verbindung testen", "Probar la conexión de IA", "Kiểm tra kết nối AI"));
        entries.Add("Catalog.Logs", new(
            "Prepare diagnostic logs for support", "Preparare i log diagnostici per l’assistenza", "Préparer les journaux pour l’assistance",
            "Diagnoseprotokolle für den Support vorbereiten", "Preparar registros de diagnóstico para soporte", "Chuẩn bị nhật ký chẩn đoán cho hỗ trợ"));
        entries.Add("Catalog.Where", new(
            "Find where HelpMe is installed", "Trovare dove è installato HelpMe", "Trouver où HelpMe est installé",
            "Installationsort von HelpMe finden", "Buscar dónde está instalado HelpMe", "Tìm vị trí cài đặt HelpMe"));
        entries.Add("Catalog.Path", new(
            "Manage the hm command in PATH", "Gestire il comando hm nel PATH", "Gérer la commande hm dans le PATH",
            "Den Befehl hm im PATH verwalten", "Gestionar el comando hm en PATH", "Quản lý lệnh hm trong PATH"));
        entries.Add("Catalog.Font", new(
            "Install the terminal font", "Installare il font del terminale", "Installer la police du terminal",
            "Terminalschrift installieren", "Instalar la fuente de la terminal", "Cài phông chữ terminal"));
        entries.Add("Catalog.FontPreview", new(
            "Preview font installation", "Simulare l’installazione del font", "Simuler l’installation de la police",
            "Schriftinstallation simulieren", "Simular la instalación de la fuente", "Xem trước việc cài phông chữ"));
        entries.Add("Catalog.Version", new(
            "Show the installed version", "Vedere la versione installata", "Afficher la version installée",
            "Installierte Version anzeigen", "Ver la versión instalada", "Xem phiên bản đã cài"));
        entries.Add("Catalog.Licenses", new(
            "Read third-party licenses", "Leggere le licenze di terze parti", "Lire les licences tierces",
            "Drittlizenzen lesen", "Leer licencias de terceros", "Đọc giấy phép bên thứ ba"));
        entries.Add("Catalog.Reset", new(
            "Restart first-time setup", "Rifare la configurazione iniziale", "Relancer la configuration initiale",
            "Ersteinrichtung neu starten", "Reiniciar la configuración inicial", "Chạy lại thiết lập ban đầu"));
        entries.Add("Catalog.ResetAll", new(
            "Delete local database data and restart setup", "Cancellare i dati del database locale e rifare la configurazione", "Effacer les données de la base locale et relancer la configuration",
            "Lokale Datenbankdaten löschen und Einrichtung neu starten", "Borrar los datos de la base local y reiniciar la configuración", "Xóa dữ liệu trong cơ sở dữ liệu cục bộ và thiết lập lại"));
        entries.Add("Catalog.Lenna", new(
            "Display the Lenna image", "Visualizzare l’immagine Lenna", "Afficher l’image Lenna",
            "Lenna-Bild anzeigen", "Mostrar la imagen Lenna", "Hiển thị hình Lenna"));
        entries.Add("Catalog.Text", new(
            "What would you like to do?", "Cosa vorresti fare?", "Que souhaitez-vous faire ?",
            "Was möchtest du tun?", "¿Qué te gustaría hacer?", "Bạn muốn làm gì?"));
        entries.Add("Catalog.Source", new(
            "Source file or directory", "File o cartella di origine", "Fichier ou dossier source",
            "Quelldatei oder -ordner", "Archivo o carpeta de origen", "Tệp hoặc thư mục nguồn"));
        entries.Add("Catalog.Target", new(
            "Destination path", "Percorso di destinazione", "Chemin de destination",
            "Zielpfad", "Ruta de destino", "Đường dẫn đích"));
        entries.Add("Catalog.Pattern", new(
            "File pattern", "Filtro dei file", "Motif de fichier",
            "Dateimuster", "Patrón de archivo", "Mẫu tên tệp"));
        entries.Add("Catalog.Prefix", new(
            "New filename prefix", "Prefisso per i nuovi nomi", "Préfixe des nouveaux noms",
            "Präfix für neue Dateinamen", "Prefijo para los nombres nuevos", "Tiền tố tên tệp mới"));
        entries.Add("Catalog.PlanId", new(
            "Saved plan ID", "ID del piano salvato", "Identifiant du plan enregistré",
            "ID des gespeicherten Plans", "ID del plan guardado", "ID kế hoạch đã lưu"));
        entries.Add("Catalog.Memory", new(
            "Text to remember", "Testo da ricordare", "Texte à mémoriser",
            "Zu merkender Text", "Texto para recordar", "Nội dung cần ghi nhớ"));
        entries.Add("Catalog.MemoryId", new(
            "Memory ID or description", "ID o descrizione del ricordo", "Identifiant ou description du souvenir",
            "ID oder Beschreibung der Erinnerung", "ID o descripción del recuerdo", "ID hoặc mô tả ghi nhớ"));
        entries.Add("Oobe.Practice", new(
            "Try my first command in chat", "Prova il tuo primo comando in chat", "Essayer ma première commande dans le chat",
            "Meinen ersten Befehl im Chat ausprobieren", "Probar mi primer comando en el chat", "Thử lệnh đầu tiên trong cuộc trò chuyện"));
        entries.Add("Oobe.PracticeHint", new(
            "List up to ten entries in this folder. Review the command, then run, copy, or cancel it.", "Guarda fino a dieci elementi di questa cartella. Controlla il comando, poi scegli se eseguirlo, copiarlo o annullare.", "Affichez jusqu’à dix éléments de ce dossier. Vérifiez la commande, puis exécutez-la, copiez-la ou annulez.",
            "Bis zu zehn Einträge dieses Ordners anzeigen. Prüfe den Befehl, dann ausführen, kopieren oder abbrechen.", "Muestra hasta diez elementos de esta carpeta. Revisa el comando y elige ejecutarlo, copiarlo o cancelar.", "Liệt kê tối đa mười mục trong thư mục này. Kiểm tra lệnh rồi chọn chạy, sao chép hoặc hủy."));
        entries.Add("Logs.Prepared", new(
            English: "Support ZIP created on your desktop: {0} ({1} log files).",
            Italian: "ZIP per l’assistenza creato sul desktop: {0} ({1} file di log).",
            French: "ZIP d’assistance créé sur votre bureau : {0} ({1} fichiers journaux).",
            German: "Support-ZIP auf dem Desktop erstellt: {0} ({1} Protokolldateien).",
            Spanish: "ZIP de soporte creado en el escritorio: {0} ({1} archivos de registro).",
            Vietnamese: "Đã tạo ZIP hỗ trợ trên màn hình nền: {0} ({1} tệp nhật ký)."));
        entries.Add("Logs.ReviewBeforeSending", new(
            English: "Nothing was sent. Inspect the ZIP, then attach it to your support email.",
            Italian: "Non è stato inviato nulla. Controlla lo ZIP, poi allegalo all’email per l’assistenza.",
            French: "Rien n’a été envoyé. Vérifiez le ZIP, puis joignez-le à votre e-mail d’assistance.",
            German: "Es wurde nichts gesendet. Prüfe das ZIP und hänge es dann an deine Support-E-Mail an.",
            Spanish: "No se ha enviado nada. Revisa el ZIP y adjúntalo al correo de soporte.",
            Vietnamese: "Chưa có gì được gửi. Hãy kiểm tra ZIP rồi đính kèm vào email hỗ trợ."));
        entries.Add("Startup.Failed", new(
            English: "HelpMe could not start ({0}). Diagnostic logs: {1}",
            Italian: "HelpMe non è riuscito ad avviarsi ({0}). Log diagnostici: {1}",
            French: "HelpMe n’a pas pu démarrer ({0}). Journaux de diagnostic : {1}",
            German: "HelpMe konnte nicht starten ({0}). Diagnoseprotokolle: {1}",
            Spanish: "HelpMe no pudo iniciarse ({0}). Registros de diagnóstico: {1}",
            Vietnamese: "HelpMe không thể khởi động ({0}). Nhật ký chẩn đoán: {1}"));
        entries.Add("Startup.PressEnter", new(
            English: "Press Enter to close. You can send the diagnostic logs to support.",
            Italian: "Premi Invio per chiudere. Puoi inviare i log diagnostici all’assistenza.",
            French: "Appuyez sur Entrée pour fermer. Vous pouvez envoyer les journaux à l’assistance.",
            German: "Drücke Enter zum Schließen. Du kannst die Diagnoseprotokolle an den Support senden.",
            Spanish: "Pulsa Intro para cerrar. Puedes enviar los registros al soporte.",
            Vietnamese: "Nhấn Enter để đóng. Bạn có thể gửi nhật ký chẩn đoán cho bộ phận hỗ trợ."));
        entries.Add("Home.CheckboxHelp", new(
            English: "Space selects or clears the checkbox. Enter continues.",
            Italian: "Spazio seleziona o deseleziona la casella. Invio continua.",
            French: "Espace coche ou décoche la case. Entrée continue.",
            German: "Leertaste aktiviert oder deaktiviert das Kästchen. Eingabetaste fährt fort.",
            Spanish: "Espacio marca o desmarca la casilla. Intro continúa.",
            Vietnamese: "Phím cách chọn hoặc bỏ chọn. Enter để tiếp tục."));
        entries.Add("Home.Title", new(
            English: "Home", Italian: "Home", French: "Accueil",
            German: "Start", Spanish: "Inicio", Vietnamese: "Trang chủ"));
        entries.Add("Home.ViewKeys", new(
            English: "/ Search · F1 Help · F2 About",
            Italian: "/ Cerca · F1 Guida · F2 Informazioni",
            French: "/ Chercher · F1 Aide · F2 À propos",
            German: "/ Suchen · F1 Hilfe · F2 Info",
            Spanish: "/ Buscar · F1 Ayuda · F2 Acerca de",
            Vietnamese: "/ Tìm · F1 Trợ giúp · F2 Giới thiệu"));
        entries.Add("Home.ExitHint", new(
            English: "Return to your shell prompt.",
            Italian: "Torna al prompt della shell.",
            French: "Revenez à l’invite de votre terminal.",
            German: "Kehre zur Eingabeaufforderung zurück.",
            Spanish: "Vuelve al prompt de tu terminal.",
            Vietnamese: "Quay lại dấu nhắc shell."));
        entries.Add("Home.NavigationKeys", new(
            English: "↑/↓ Move · Enter Open · 1–8 Open · Esc Exit",
            Italian: "↑/↓ Scegli · Invio Apri · 1–8 Apri · Esc Esci",
            French: "↑/↓ Choisir · Entrée Ouvrir · 1–8 Ouvrir · Échap Quitter",
            German: "↑/↓ Wählen · Enter Öffnen · 1–8 Öffnen · Esc Beenden",
            Spanish: "↑/↓ Elegir · Intro Abrir · 1–8 Abrir · Esc Salir",
            Vietnamese: "↑/↓ Chọn · Enter Mở · 1–8 Mở · Esc Thoát"));
        entries.Add("Home.CompactKeys", new(
            "/ Search · F1 Help · F2 Info · ↑/↓ · Enter/1–8 · Esc",
            "/ Cerca · F1 Guida · F2 Info · ↑/↓ · Invio/1–8 · Esc",
            "/ Chercher · F1 Aide · F2 Info · ↑/↓ · Entrée/1–8 · Échap",
            "/ Suche · F1 Hilfe · F2 Info · ↑/↓ · Enter/1–8 · Esc",
            "/ Buscar · F1 Ayuda · F2 Info · ↑/↓ · Intro/1–8 · Esc",
            "/ Tìm · F1 Trợ giúp · F2 Info · ↑/↓ · Enter/1–8 · Esc"));
        entries.Add("Home.Question", new(
            English: "What would you like to do?",
            Italian: "Cosa vuoi fare?",
            French: "Que souhaitez-vous faire ?",
            German: "Was möchtest du tun?",
            Spanish: "¿Qué quieres hacer?",
            Vietnamese: "Bạn muốn làm gì?"));
        entries.Add("Home.StarPrompt", new(
            English: "If you like HelpMe, give it a star on GitHub.",
            Italian: "Se ti piace HelpMe, lascia una stella su GitHub.",
            French: "Si HelpMe vous plaît, laissez-lui une étoile sur GitHub.",
            German: "Wenn dir HelpMe gefällt, gib dem Projekt einen Stern auf GitHub.",
            Spanish: "Si te gusta HelpMe, dale una estrella en GitHub.",
            Vietnamese: "Nếu bạn thích HelpMe, hãy tặng dự án một ngôi sao trên GitHub."));
        entries.Add("Home.Hint", new(
            English: "↑/↓ choose · Enter opens · 1–8 shortcuts · 0/Esc exits",
            Italian: "↑/↓ scegli · Invio apre · 1–8 scorciatoie · 0/Esc esce",
            French: "↑/↓ choisir · Entrée ouvrir · 1–8 raccourcis · 0/Échap quitter",
            German: "↑/↓ auswählen · Eingabe öffnen · 1–8 Direktwahl · 0/Esc beenden",
            Spanish: "↑/↓ elegir · Intro abrir · 1–8 accesos directos · 0/Esc salir",
            Vietnamese: "↑/↓ chọn · Enter mở · 1–8 phím tắt · 0/Esc thoát"));
        entries.Add("Home.Chat", new(
            English: "Start a chat",
            Italian: "Apri la chat",
            French: "Ouvrir le chat",
            German: "Chat öffnen",
            Spanish: "Abrir el chat",
            Vietnamese: "Mở trò chuyện"));
        entries.Add("Home.ChatHint", new(
            English: "Describe your goal. Try a command and continue from its output.",
            Italian: "Descrivi il tuo obiettivo. Prova un comando e prosegui dal risultato.",
            French: "Décrivez votre objectif. Essayez une commande et poursuivez à partir du résultat.",
            German: "Beschreibe dein Ziel. Probiere einen Befehl aus und arbeite mit der Ausgabe weiter.",
            Spanish: "Describe tu objetivo. Prueba un comando y continúa a partir del resultado.",
            Vietnamese: "Mô tả mục tiêu, thử một lệnh rồi tiếp tục từ kết quả."));
        entries.Add("Home.Script", new(
            English: "Write a script",
            Italian: "Scrivi uno script",
            French: "Écrire un script",
            German: "Skript schreiben",
            Spanish: "Escribir un script",
            Vietnamese: "Viết tập lệnh"));
        entries.Add("Home.ScriptHint", new(
            English: "Describe what you want to automate.",
            Italian: "Descrivi cosa vuoi automatizzare.",
            French: "Décrivez ce que vous souhaitez automatiser.",
            German: "Beschreibe, was du automatisieren möchtest.",
            Spanish: "Describe qué quieres automatizar.",
            Vietnamese: "Mô tả điều bạn muốn tự động hóa."));
        entries.Add("Home.Diagnose", new(
            English: "Diagnose an error",
            Italian: "Analizza un errore",
            French: "Analyser une erreur",
            German: "Fehler analysieren",
            Spanish: "Analizar un error",
            Vietnamese: "Phân tích lỗi"));
        entries.Add("Home.DiagnoseHint", new(
            English: "Paste the error and get help finding the cause.",
            Italian: "Incolla l’errore e troviamo la causa.",
            French: "Collez l’erreur pour en chercher la cause.",
            German: "Füge die Fehlermeldung ein und finde die Ursache.",
            Spanish: "Pega el error y busquemos la causa.",
            Vietnamese: "Dán thông báo lỗi để tìm nguyên nhân."));
        entries.Add("Home.Memories", new(
            English: "Browse saved memories",
            Italian: "Consulta le memorie",
            French: "Consulter les souvenirs",
            German: "Erinnerungen ansehen",
            Spanish: "Consultar los recuerdos",
            Vietnamese: "Xem ghi nhớ đã lưu"));
        entries.Add("Home.MemoriesHint", new(
            English: "Review and manage what HelpMe remembers.",
            Italian: "Rivedi e gestisci cosa ricorda HelpMe.",
            French: "Vérifiez et gérez ce que HelpMe retient.",
            German: "Prüfe und verwalte, was HelpMe sich merkt.",
            Spanish: "Revisa y gestiona lo que recuerda HelpMe.",
            Vietnamese: "Xem lại và quản lý điều HelpMe ghi nhớ."));
        entries.Add("Home.Skills", new(
            English: "Manage skills",
            Italian: "Gestisci le skill",
            French: "Gérer les compétences",
            German: "Skills verwalten",
            Spanish: "Gestionar las skills",
            Vietnamese: "Quản lý kỹ năng"));
        entries.Add("Home.SkillsHint", new(
            English: "Discover and enable instructions for specific tasks.",
            Italian: "Scopri e abilita istruzioni per attività specifiche.",
            French: "Découvrez et activez des instructions pour des tâches précises.",
            German: "Entdecke und aktiviere Anweisungen für bestimmte Aufgaben.",
            Spanish: "Descubre y activa instrucciones para tareas concretas.",
            Vietnamese: "Khám phá và bật hướng dẫn cho tác vụ cụ thể."));
        entries.Add("Home.Settings", new(
            English: "Open settings",
            Italian: "Apri le impostazioni",
            French: "Ouvrir les réglages",
            German: "Einstellungen öffnen",
            Spanish: "Abrir los ajustes",
            Vietnamese: "Mở cài đặt"));
        entries.Add("Home.SettingsHint", new(
            English: "Language, appearance, AI and privacy choices.",
            Italian: "Lingua, aspetto, AI e scelte sulla privacy.",
            French: "Langue, apparence, IA et confidentialité.",
            German: "Sprache, Aussehen, KI und Datenschutz.",
            Spanish: "Idioma, aspecto, IA y privacidad.",
            Vietnamese: "Ngôn ngữ, giao diện, AI và quyền riêng tư."));
        entries.Add("Home.Help", new(
            English: "Open the guide",
            Italian: "Apri la guida",
            French: "Ouvrir le guide",
            German: "Anleitung öffnen",
            Spanish: "Abrir la guía",
            Vietnamese: "Mở hướng dẫn"));
        entries.Add("Home.HelpHint", new(
            English: "Find commands and practical examples.",
            Italian: "Trova comandi ed esempi pratici.",
            French: "Trouvez les commandes et des exemples pratiques.",
            German: "Finde Befehle und praktische Beispiele.",
            Spanish: "Encuentra comandos y ejemplos prácticos.",
            Vietnamese: "Tìm lệnh và ví dụ thực tế."));
        entries.Add("Home.Exit", new(
            English: "Exit",
            Italian: "Esci",
            French: "Quitter",
            German: "Beenden",
            Spanish: "Salir",
            Vietnamese: "Thoát"));
        entries.Add("Home.Redirected", new(
            English: "Open hm in an interactive terminal to use this menu. For the command guide, run hm --help.",
            Italian: "Apri hm in un terminale interattivo per usare il menu. Per la guida ai comandi, esegui hm --help.",
            French: "Ouvrez hm dans un terminal interactif pour utiliser ce menu. Guide des commandes : hm --help.",
            German: "Öffne hm in einem interaktiven Terminal. Die Befehlsübersicht findest du mit hm --help.",
            Spanish: "Abre hm en un terminal interactivo para usar este menú. Guía de comandos: hm --help.",
            Vietnamese: "Mở hm trong terminal tương tác để dùng menu. Hướng dẫn lệnh: hm --help."));
        entries.Add("Home.ScriptRequest", new(
            English: "What should the script do?",
            Italian: "Cosa deve fare lo script?",
            French: "Que doit faire le script ?",
            German: "Was soll das Skript tun?",
            Spanish: "¿Qué debe hacer el script?",
            Vietnamese: "Script cần làm gì?"));
        entries.Add("Home.ErrorRequest", new(
            English: "Paste the error you want to understand",
            Italian: "Incolla l’errore che vuoi capire",
            French: "Collez l’erreur à comprendre",
            German: "Füge die Fehlermeldung ein",
            Spanish: "Pega el error que quieres entender",
            Vietnamese: "Dán lỗi bạn muốn tìm hiểu"));
        entries.Add("Home.InputHelp", new(
            English: "Leave empty to return to the menu.",
            Italian: "Lascia vuoto per tornare al menu.",
            French: "Laissez vide pour revenir au menu.",
            German: "Leer lassen, um zum Menü zurückzukehren.",
            Spanish: "Déjalo vacío para volver al menú.",
            Vietnamese: "Để trống để quay lại menu."));
        entries.Add("Home.Desktop", new(
            English: "Add HelpMe to your desktop?",
            Italian: "Aggiungere HelpMe al desktop?",
            French: "Ajouter HelpMe au bureau ?",
            German: "HelpMe zum Desktop hinzufügen?",
            Spanish: "¿Añadir HelpMe al escritorio?",
            Vietnamese: "Thêm HelpMe vào màn hình nền?"));
        entries.Add("Home.DesktopHelp", new(
            English: "A desktop icon opens hm in your Windows default terminal. Select the checkbox to add it.",
            Italian: "Un’icona sul desktop apre hm nel terminale predefinito di Windows. Seleziona la casella per aggiungerla.",
            French: "Une icône ouvre hm dans le terminal Windows par défaut. Cochez la case pour l’ajouter au bureau.",
            German: "Ein Desktop-Symbol öffnet hm im Windows-Standardterminal. Aktiviere das Kästchen, um es hinzuzufügen.",
            Spanish: "Un icono abre hm en el terminal predeterminado de Windows. Marca la casilla para añadirlo al escritorio.",
            Vietnamese: "Biểu tượng trên màn hình nền mở hm trong terminal mặc định của Windows. Chọn ô để thêm biểu tượng."));
        entries.Add("Home.DesktopCreated", new(
            English: "Desktop shortcut created. You can open HelpMe with a double-click.",
            Italian: "Collegamento sul desktop creato. Ora puoi aprire HelpMe con un doppio clic.",
            French: "Raccourci créé. Ouvrez HelpMe d’un double-clic.",
            German: "Desktop-Verknüpfung erstellt. Öffne HelpMe mit einem Doppelklick.",
            Spanish: "Acceso directo creado. Abre HelpMe con doble clic.",
            Vietnamese: "Đã tạo lối tắt. Nhấp đúp để mở HelpMe."));
        entries.Add("Home.DesktopExists", new(
            English: "A HelpMe desktop shortcut already exists. It has been left unchanged.",
            Italian: "Sul desktop esiste già un collegamento HelpMe. È stato mantenuto.",
            French: "Un raccourci HelpMe existe déjà sur le bureau. Il est conservé.",
            German: "Eine HelpMe-Verknüpfung existiert bereits und bleibt unverändert.",
            Spanish: "Ya existe un acceso directo de HelpMe. Se ha conservado.",
            Vietnamese: "Lối tắt HelpMe đã tồn tại và được giữ nguyên."));
        entries.Add("Home.DesktopFailed", new(
            English: "The desktop shortcut could not be created. You can still start the app with hm.",
            Italian: "Non è stato possibile creare il collegamento sul desktop. Puoi comunque avviare l’app con hm.",
            French: "Impossible de créer le raccourci. Vous pouvez toujours lancer l’application avec hm.",
            German: "Die Desktop-Verknüpfung konnte nicht erstellt werden. Du kannst die App weiterhin mit hm starten.",
            Spanish: "No se pudo crear el acceso directo. Puedes iniciar la aplicación con hm.",
            Vietnamese: "Không thể tạo lối tắt. Bạn vẫn có thể mở ứng dụng bằng hm."));
    }

    #endregion
}
