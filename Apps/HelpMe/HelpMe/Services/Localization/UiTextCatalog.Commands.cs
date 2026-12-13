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

    /// <summary>Adds the complete six-language commands UI catalog.</summary>
    /// <param name="entries">The catalog receiving localized command labels and notices.</param>
    private static void AddCommandsEntries(Dictionary<string, LocalizedText> entries)
    {
        entries.Add("Cli.CommandConflict", new(
            English: "Commands '{0}' and '{1}' cannot be combined.",
            Italian: "I comandi '{0}' e '{1}' non possono essere combinati.",
            French: "Les commandes '{0}' et '{1}' ne peuvent pas être combinées.",
            German: "Die Befehle '{0}' und '{1}' können nicht kombiniert werden.",
            Spanish: "Los comandos '{0}' y '{1}' no se pueden combinar.",
            Vietnamese: "Không thể kết hợp các lệnh '{0}' và '{1}'."));
        entries.Add("Cli.DryRunScope", new(
            English: "--dry-run is currently supported only with --install-font.",
            Italian: "--dry-run è supportato solo insieme a --install-font.",
            French: "--dry-run est pris en charge uniquement avec --install-font.",
            German: "--dry-run wird derzeit nur mit --install-font unterstützt.",
            Spanish: "--dry-run solo se admite junto con --install-font.",
            Vietnamese: "--dry-run hiện chỉ được hỗ trợ cùng --install-font."));
        entries.Add("Cli.Invalid", new(
            English: "Invalid command line.",
            Italian: "Riga di comando non valida.",
            French: "Ligne de commande non valide.",
            German: "Ungültige Befehlszeile.",
            Spanish: "Línea de comandos no válida.",
            Vietnamese: "Dòng lệnh không hợp lệ."));
        entries.Add("Cli.NonEmptyValueRequired", new(
            English: "{0} requires a non-empty value.",
            Italian: "{0} richiede un valore non vuoto.",
            French: "{0} exige une valeur non vide.",
            German: "{0} erfordert einen nicht leeren Wert.",
            Spanish: "{0} requiere un valor no vacío.",
            Vietnamese: "{0} yêu cầu một giá trị không rỗng."));
        entries.Add("Cli.PathAction", new(
            English: "--path accepts install, remove, or status.",
            Italian: "--path accetta install, remove oppure status.",
            French: "--path accepte install, remove ou status.",
            German: "--path akzeptiert install, remove oder status.",
            Spanish: "--path acepta install, remove o status.",
            Vietnamese: "--path chấp nhận install, remove hoặc status."));
        entries.Add("Cli.PositionalConflict", new(
            English: "A positional question cannot be combined with another command.",
            Italian: "Una domanda posizionale non può essere combinata con un altro comando.",
            French: "Une question positionnelle ne peut pas être combinée avec une autre commande.",
            German: "Eine Positionsfrage kann nicht mit einem anderen Befehl kombiniert werden.",
            Spanish: "Una pregunta posicional no se puede combinar con otro comando.",
            Vietnamese: "Không thể kết hợp câu hỏi vị trí với một lệnh khác."));
        entries.Add("Cli.QueryDuplicate", new(
            English: "--query can be specified only once.",
            Italian: "--query può essere specificato una sola volta.",
            French: "--query ne peut être indiqué qu'une seule fois.",
            German: "--query darf nur einmal angegeben werden.",
            Spanish: "--query solo puede indicarse una vez.",
            Vietnamese: "Chỉ được chỉ định --query một lần."));
        entries.Add("Cli.QueryText", new(
            English: "--query requires non-empty text.",
            Italian: "--query richiede un testo non vuoto.",
            French: "--query exige un texte non vide.",
            German: "--query erfordert einen nicht leeren Text.",
            Spanish: "--query requiere un texto no vacío.",
            Vietnamese: "--query yêu cầu nội dung không rỗng."));
        entries.Add("Cli.UnknownArgument", new(
            English: "Unknown argument '{0}'. Use --help for command syntax.",
            Italian: "Argomento sconosciuto '{0}'. Usa --help per la sintassi dei comandi.",
            French: "Argument inconnu '{0}'. Utilisez --help pour la syntaxe des commandes.",
            German: "Unbekanntes Argument '{0}'. Die Befehlssyntax finden Sie unter --help.",
            Spanish: "Argumento desconocido '{0}'. Usa --help para consultar la sintaxis.",
            Vietnamese: "Đối số không xác định '{0}'. Dùng --help để xem cú pháp lệnh."));
        entries.Add("Cli.UnsupportedLanguage", new(
            English: "Unsupported language '{0}'. Use: {1}.",
            Italian: "Lingua non supportata '{0}'. Usa: {1}.",
            French: "Langue non prise en charge '{0}'. Utilisez : {1}.",
            German: "Nicht unterstützte Sprache '{0}'. Verfügbar: {1}.",
            Spanish: "Idioma no compatible '{0}'. Usa: {1}.",
            Vietnamese: "Ngôn ngữ không được hỗ trợ '{0}'. Hãy dùng: {1}."));
        entries.Add("Cli.ValueRequired", new(
            English: "{0} requires a value.",
            Italian: "{0} richiede un valore.",
            French: "{0} exige une valeur.",
            German: "{0} erfordert einen Wert.",
            Spanish: "{0} requiere un valor.",
            Vietnamese: "{0} yêu cầu một giá trị."));
        entries.Add("Command.AiReview", new(
            English: "AI review",
            Italian: "Revisione AI",
            French: "Analyse IA",
            German: "KI-Prüfung",
            Spanish: "Revisión de IA",
            Vietnamese: "Đánh giá AI"));
        entries.Add("Command.StdinUnsent", new(
            English: "Input was not accepted. The draft is still available.",
            Italian: "Il processo non ha accettato l’input. La risposta è ancora nell’editor.",
            French: "Entrée refusée. Le brouillon est encore disponible.",
            German: "Eingabe nicht angenommen. Der Entwurf bleibt verfügbar.",
            Spanish: "Entrada no aceptada. El borrador sigue disponible.",
            Vietnamese: "Đầu vào chưa được nhận. Bản nháp vẫn còn."));
        entries.Add("Command.StdinInstructions", new(
            English: "Type or paste a reply · Enter sends · Ctrl+D closes stdin · Esc stops. If you send a reply, output stays local.",
            Italian: "Scrivi o incolla una risposta · Invio invia · Ctrl+D chiude stdin · Esc interrompe. Se invii una risposta, l’output resta locale.",
            French: "Saisissez ou collez une réponse · Entrée envoie · Ctrl+D ferme stdin · Échap arrête. Après une réponse, la sortie reste locale.",
            German: "Antwort tippen oder einfügen · Enter sendet · Strg+D schließt stdin · Esc stoppt. Nach einer Antwort bleibt die Ausgabe lokal.",
            Spanish: "Escribe o pega una respuesta · Intro envía · Ctrl+D cierra stdin · Esc detiene. Si respondes, la salida se queda en tu terminal.",
            Vietnamese: "Nhập hoặc dán câu trả lời · Enter gửi · Ctrl+D đóng stdin · Esc dừng. Nếu bạn trả lời, đầu ra chỉ hiện tại đây."));
        entries.Add("Command.Review", new("Review", "Revisione", "Révision", "Prüfung", "Revisión", "Đánh giá"));
        entries.Add("Command.ReviewPaused", new("Paused", "In pausa", "En pause", "Pausiert", "En pausa", "Tạm dừng"));
        entries.Add("Command.InlineTitle", new("Command", "Comando", "Commande", "Befehl", "Comando", "Lệnh"));
        entries.Add("Command.Picker", new("Commands", "Comandi", "Commandes", "Befehle", "Comandos", "Lệnh"));
        entries.Add("Command.Position", new("{0} of {1}", "{0} di {1}", "{0} sur {1}", "{0} von {1}", "{0} de {1}", "{0} trên {1}"));
        entries.Add("Command.Manual", new("Run manually", "Avvio manuale", "Lancer manuellement", "Manuell starten", "Ejecución manual", "Chạy thủ công"));
        entries.Add("Command.Once", new("Run this command just once?", "Vuoi eseguirlo solo questa volta?",
            "Exécuter cette commande une seule fois ?", "Diesen Befehl einmal ausführen ?", "¿Lo ejecuto solo esta vez?", "Chạy lệnh này một lần?"));
        entries.Add("Command.ManualYes", new("Yes, run", "Sì, esegui", "Oui, exécuter", "Ja, ausführen", "Sí, ejecutar", "Có, chạy"));
        entries.Add("Command.ManualNo", new("No, cancel", "No, annulla", "Non, annuler", "Nein, abbrechen", "No, cancelar", "Không, hủy"));
        entries.Add("Command.ManualKeys", new("←/→ Choose · Enter Confirm · Esc Back", "←/→ Scegli · Invio Conferma · Esc Indietro",
            "←/→ Choisir · Entrée Confirmer · Échap Retour", "←/→ Auswählen · Eingabe Bestätigen · Esc Zurück",
            "←/→ Elegir · Intro Confirmar · Esc Volver", "←/→ Chọn · Enter Xác nhận · Esc Quay lại"));
        entries.Add("Command.AutoStopped", new("Automatic run stopped", "Avvio automatico fermato", "Exécution automatique bloquée",
            "Automatischer Start gestoppt", "Inicio automático detenido", "Đã chặn chạy tự động"));
        entries.Add("Command.NoReview", new("No AI review. Automatic run stopped.", "Manca la revisione AI. Avvio automatico fermato.",
            "Sans avis IA, lancement automatique bloqué.", "Keine KI-Prüfung. Automatischer Start gestoppt.",
            "Sin revisión de IA. Inicio automático detenido.", "Thiếu đánh giá AI. Đã chặn chạy tự động."));
        entries.Add("Command.Draft", new("To prompt", "Nel prompt", "Dans l’invite", "Zur Eingabe", "Al prompt", "Đưa vào ô nhập"));
        entries.Add("Command.Skip", new("Skip", "Salta", "Passer", "Überspringen", "Omitir", "Bỏ qua"));
        entries.Add("Command.Details", new("Details", "Dettagli", "Détails", "Details", "Detalles", "Chi tiết"));
        entries.Add("Command.BadPaste", new("Unexpected control characters. Paste plain text.",
            "Ho trovato caratteri di controllo. Incolla il testo semplice.", "Caractères de contrôle détectés. Collez du texte brut.",
            "Steuerzeichen erkannt. Füge reinen Text ein.", "Hay caracteres de control. Pega texto sin formato.",
            "Phát hiện ký tự điều khiển. Hãy dán văn bản thuần."));
        entries.Add("Command.EmptySuccess", new("Completed without output.", "Completato senza output.", "Terminé sans sortie.",
            "Ohne Ausgabe abgeschlossen.", "Completado sin salida.", "Hoàn tất mà không có đầu ra."));
        entries.Add("Command.TryAgain", new("Retry", "Riprova", "Réessayer", "Erneut", "Reintentar", "Thử lại"));
        entries.Add("Command.Analyze", new("Ask AI", "Chiedi all’AI", "Demander à l’IA", "KI fragen", "Preguntar a la IA", "Hỏi AI"));
        entries.Add("Command.InputLocal", new(
            "If you reply, output stays local.", "Se rispondi, l’output resta sul dispositivo.",
            "Si vous répondez, la sortie reste locale.", "Bei einer Antwort bleibt die Ausgabe lokal.",
            "Si respondes, la salida se queda en el dispositivo.", "Nếu bạn trả lời, đầu ra chỉ hiện tại đây."));
        entries.Add("Command.SentLocal", new(
            "Reply sent · Local output only", "Risposta inviata · Output solo locale",
            "Réponse envoyée · Sortie locale", "Antwort gesendet · Nur lokale Ausgabe",
            "Respuesta enviada · Salida local", "Đã gửi câu trả lời · Đầu ra cục bộ"));
        entries.Add("Command.InProgress", new("Running", "In esecuzione", "En cours", "Wird ausgeführt", "En curso", "Đang chạy"));
        entries.Add("Command.InlineRisk", new("Risk", "Rischio", "Risque", "Risiko", "Riesgo", "Rủi ro"));
        entries.Add("Command.LogLimit", new(
            "Earlier output omitted.", "Le prime righe sono state omesse.", "Premières lignes omises.",
            "Frühere Zeilen ausgelassen.", "Se omitieron las primeras líneas.", "Đã lược bớt các dòng đầu."));
        entries.Add("Command.SendLine", new("Send", "Invia", "Envoyer", "Senden", "Enviar", "Gửi"));
        entries.Add("Command.Stop", new("Stop", "Interrompi", "Arrêter", "Stoppen", "Detener", "Dừng"));
        entries.Add("Command.InputEnd", new("End input", "Fine input", "Fin de saisie", "Eingabe beenden", "Fin de entrada", "Kết thúc nhập"));
        entries.Add("Command.Waiting", new(
            "No output yet.", "Il comando non ha ancora prodotto output.", "Aucune sortie pour le moment.",
            "Noch keine Ausgabe.", "Aún no hay salida.", "Chưa có đầu ra."));
        entries.Add("Command.LastOutput", new(
            "Last output {0} ago", "Ultimo output {0} fa", "Dernière sortie il y a {0}",
            "Letzte Ausgabe vor {0}", "Última salida hace {0}", "Đầu ra gần nhất cách đây {0}"));
        entries.Add("Command.Partial", new("Partial output", "Output parziale", "Sortie partielle", "Teilausgabe", "Salida parcial", "Đầu ra một phần"));
        entries.Add("Command.Execute", new(
            English: "Run",
            Italian: "Esegui",
            French: "Exécuter",
            German: "Ausführen",
            Spanish: "Ejecutar",
            Vietnamese: "Chạy"));
        entries.Add("Command.Edit", new("Edit command", "Modifica comando", "Modifier la commande",
            "Befehl bearbeiten", "Editar comando", "Sửa lệnh"));
        entries.Add("Command.EditKeys", new(
            "Enter reviews the edited command. Shift+Enter adds a line. Esc cancels.",
            "Invio riesamina il comando. Maiusc+Invio aggiunge una riga. Esc annulla.",
            "Entrée relance la vérification. Maj+Entrée ajoute une ligne. Échap annule.",
            "Enter prüft den bearbeiteten Befehl. Umschalt+Enter fügt eine Zeile ein. Esc bricht ab.",
            "Intro vuelve a revisar el comando. Mayús+Intro añade una línea. Esc cancela.",
            "Enter để đánh giá lại lệnh. Shift+Enter thêm dòng. Esc để hủy."));
        entries.Add("Command.EditorKeys", new(
            "Enter Review · Shift+Enter New line · Ctrl+U Clear · Esc Back",
            "Invio Anteprima · Maiusc+Invio A capo · Ctrl+U Svuota · Esc Indietro",
            "Entrée Aperçu · Maj+Entrée Nouvelle ligne · Ctrl+U Effacer · Échap Retour",
            "Enter Vorschau · Umschalt+Enter Neue Zeile · Strg+U Leeren · Esc Zurück",
            "Intro Vista previa · Mayús+Intro Nueva línea · Ctrl+U Borrar · Esc Atrás",
            "Enter Xem trước · Shift+Enter Xuống dòng · Ctrl+U Xóa · Esc Quay lại"));
        entries.Add("Command.EditorLine", new(
            "Line {0} of {1}", "Riga {0} di {1}", "Ligne {0} sur {1}",
            "Zeile {0} von {1}", "Línea {0} de {1}", "Dòng {0} trên {1}"));
        entries.Add("Command.Reviewing", new(
            "Checking command…",
            "Verifico il comando…",
            "Vérification de la commande…",
            "Befehl wird geprüft…",
            "Revisando el comando…",
            "Đang kiểm tra lệnh…"));
        entries.Add("Command.Authorize", new(
            English: "Run this command?",
            Italian: "Eseguo questo comando?",
            French: "Exécuter cette commande ?",
            German: "Diesen Befehl ausführen?",
            Spanish: "¿Ejecuto este comando?",
            Vietnamese: "Chạy lệnh này?"));
        entries.Add("Command.ReviewScroll", new(
            English: "{0}–{1} of {2} · PgUp/PgDn scroll",
            Italian: "{0}–{1} di {2} · PgSu/PgGiù scorri",
            French: "{0}–{1} sur {2} · PgUp/PgDn défiler",
            German: "{0}–{1} von {2} · Bild↑/Bild↓ blättern",
            Spanish: "{0}–{1} de {2} · RePág/AvPág desplaza",
            Vietnamese: "{0}–{1} trên {2} · PgUp/PgDn cuộn"));
        entries.Add("Command.ReviewBack", new(
            "Enter/Esc {0}", "Invio/Esc {0}", "Entrée/Échap {0}",
            "Enter/Esc {0}", "Intro/Esc {0}", "Enter/Esc {0}"));
        entries.Add("Command.ReviewScrollKeys", new(
            "PgUp/PgDn scroll", "PgSu/PgGiù scorri", "PgUp/PgDn défiler",
            "Bild↑/Bild↓ blättern", "RePág/AvPág desplazar", "PgUp/PgDn cuộn"));
        entries.Add("Command.Accepted", new(
            English: "Command accepted: {0}",
            Italian: "Comando accettato: {0}",
            French: "Commande acceptée : {0}",
            German: "Befehl akzeptiert: {0}",
            Spanish: "Comando aceptado: {0}",
            Vietnamese: "Đã chấp nhận lệnh: {0}"));
        entries.Add("Command.Copy", new(
            English: "Copy command without running it",
            Italian: "Copia il comando senza eseguirlo",
            French: "Copier la commande sans l’exécuter",
            German: "Befehl kopieren, ohne ihn auszuführen",
            Spanish: "Copiar el comando sin ejecutarlo",
            Vietnamese: "Sao chép lệnh mà không chạy"));
        entries.Add("Command.CopyAndExit", new(
            English: "Copy command to clipboard and exit",
            Italian: "Copia comando negli appunti e chiudi",
            French: "Copier la commande dans le presse-papiers et quitter",
            German: "Befehl in die Zwischenablage kopieren und beenden",
            Spanish: "Copiar el comando al portapapeles y salir",
            Vietnamese: "Sao chép lệnh vào bảng nhớ tạm và thoát"));

        entries.Add("Command.ShortCopy", new(
            English: "Copy",
            Italian: "Copia",
            French: "Copier",
            German: "Kopieren",
            Spanish: "Copiar",
            Vietnamese: "Sao chép"));
        entries.Add("Command.ShortCopyAndExit", new(
            English: "Copy and exit",
            Italian: "Copia ed esci",
            French: "Copier et quitter",
            German: "Kopieren und beenden",
            Spanish: "Copiar y salir",
            Vietnamese: "Sao chép và thoát"));

        entries.Add("Command.Copied", new(
            English: "Command copied. Nothing was executed.",
            Italian: "Comando copiato. Non è stato eseguito nulla.",
            French: "Commande copiée. Rien n’a été exécuté.",
            German: "Befehl kopiert. Nichts wurde ausgeführt.",
            Spanish: "Comando copiado. No se ejecutó nada.",
            Vietnamese: "Đã sao chép lệnh. Không có lệnh nào được chạy."));
        entries.Add("Command.CopyFailed", new(
            English: "Could not copy the command. Nothing was executed.",
            Italian: "Impossibile copiare il comando. Non è stato eseguito nulla.",
            French: "Impossible de copier la commande. Rien n’a été exécuté.",
            German: "Befehl konnte nicht kopiert werden. Nichts wurde ausgeführt.",
            Spanish: "No se pudo copiar el comando. No se ejecutó nada.",
            Vietnamese: "Không thể sao chép lệnh. Không có lệnh nào được chạy."));
        entries.Add("Command.Cancelled", new(
            English: "Command cancelled; nothing was executed.",
            Italian: "Comando annullato; non è stato eseguito nulla.",
            French: "Commande annulée ; rien n'a été exécuté.",
            German: "Befehl abgebrochen; nichts wurde ausgeführt.",
            Spanish: "Comando cancelado; no se ejecutó nada.",
            Vietnamese: "Đã hủy lệnh; không có gì được thực thi."));
        entries.Add("Command.Elapsed", new(
            English: "Elapsed",
            Italian: "Durata",
            French: "Durée",
            German: "Dauer",
            Spanish: "Duración",
            Vietnamese: "Thời gian"));
        entries.Add("Command.ExitCode", new(
            English: "Exit code",
            Italian: "Codice uscita",
            French: "Code de sortie",
            German: "Exitcode",
            Spanish: "Código de salida",
            Vietnamese: "Mã thoát"));
        entries.Add("Command.LocalReview", new(
            English: "Local review",
            Italian: "Revisione locale",
            French: "Analyse locale",
            German: "Lokale Prüfung",
            Spanish: "Revisión local",
            Vietnamese: "Đánh giá cục bộ"));
        entries.Add("Command.Output", new(
            English: "Command output",
            Italian: "Output comando",
            French: "Sortie de commande",
            German: "Befehlsausgabe",
            Spanish: "Salida del comando",
            Vietnamese: "Đầu ra lệnh"));
        entries.Add("Command.NoOutput", new(
            English: "The command produced no output.",
            Italian: "Il comando non ha prodotto output.",
            French: "La commande n’a produit aucune sortie.",
            German: "Der Befehl hat keine Ausgabe erzeugt.",
            Spanish: "El comando no produjo ninguna salida.",
            Vietnamese: "Lệnh không tạo đầu ra."));
        entries.Add("Command.ReportOutputProblem", new(
            English: "Report a problem with the command output",
            Italian: "Segnala un problema con l'output del comando",
            French: "Signaler un problème avec la sortie de la commande",
            German: "Ein Problem mit der Befehlsausgabe melden",
            Spanish: "Informar de un problema con la salida del comando",
            Vietnamese: "Báo cáo sự cố với đầu ra lệnh"));
        entries.Add("Command.LiveKeys", new(
            English: "Esc: stop this command · No automatic time limit",
            Italian: "Esc: interrompi questo comando · Nessun limite automatico di durata",
            French: "Échap : arrêter cette commande · Aucune limite de durée automatique",
            German: "Esc: Diesen Befehl stoppen · Kein automatisches Zeitlimit",
            Spanish: "Esc: detener este comando · Sin límite de tiempo automático",
            Vietnamese: "Esc: dừng lệnh này · Không giới hạn thời gian tự động"));
        entries.Add("Command.Interrupted", new(
            English: "interrupted", Italian: "interrotto", French: "interrompue",
            German: "abgebrochen", Spanish: "interrumpido", Vietnamese: "đã dừng"));
        entries.Add("Command.RetryHint", new(
            English: "/retry opens the last failed command for editing.",
            Italian: "/retry apre nell’editor l’ultimo comando fallito.",
            French: "/retry ouvre la dernière commande en échec dans l’éditeur.",
            German: "/retry öffnet den zuletzt fehlgeschlagenen Befehl im Editor.",
            Spanish: "/retry abre el último comando fallido en el editor.",
            Vietnamese: "/retry mở lệnh lỗi gần nhất để chỉnh sửa."));
        entries.Add("Command.NoRetry", new(
            English: "There is no failed command in this chat.",
            Italian: "In questa chat non ci sono comandi falliti.",
            French: "Aucune commande n’a échoué dans cette conversation.",
            German: "In diesem Chat ist kein Befehl fehlgeschlagen.",
            Spanish: "No hay comandos fallidos en esta conversación.",
            Vietnamese: "Chưa có lệnh nào thất bại trong cuộc trò chuyện này."));
        entries.Add("Command.RetryContext", new(
            English: "Retry in {0} · {1}",
            Italian: "Riprova in {0} · {1}",
            French: "Réessayer dans {0} · {1}",
            German: "Erneut versuchen in {0} · {1}",
            Spanish: "Reintentar en {0} · {1}",
            Vietnamese: "Thử lại trong {0} · {1}"));
        entries.Add("Command.Explain", new(
            English: "Explain command",
            Italian: "Spiegami il comando",
            French: "Expliquer la commande",
            German: "Befehl erklären",
            Spanish: "Explicar el comando",
            Vietnamese: "Giải thích lệnh"));
        entries.Add("Command.ExplanationLocal", new(
            English: "AI explanation unavailable. The local review covers known effects.",
            Italian: "Spiegazione AI non disponibile. La verifica locale indica gli effetti riconosciuti.",
            French: "Explication IA indisponible. La vérification locale indique les effets connus.",
            German: "KI-Erklärung nicht verfügbar. Die lokale Prüfung zeigt bekannte Auswirkungen.",
            Spanish: "Explicación de IA no disponible. La revisión local indica los efectos conocidos.",
            Vietnamese: "Chưa có giải thích từ AI. Phần đánh giá cục bộ nêu các tác động đã biết."));
        entries.Add("Command.BackToReview", new(
            English: "Return to preview",
            Italian: "Torna all’anteprima",
            French: "Revenir à l’aperçu",
            German: "Zurück zur Vorschau",
            Spanish: "Volver a la vista previa",
            Vietnamese: "Quay lại bản xem trước"));
        entries.Add("Command.TerminalTitle", new(
            English: "Use my terminal",
            Italian: "Usa il mio terminale",
            French: "Utiliser mon terminal",
            German: "Eigenes Terminal verwenden",
            Spanish: "Usar mi terminal",
            Vietnamese: "Dùng terminal của tôi"));
        entries.Add("Command.TerminalHandoff", new(
            English: "Open {0} in another terminal at {1}. Run the reviewed command there and enter any credentials there. Come back here to verify the result.",
            Italian: "Apri {0} in un altro terminale nella cartella {1}. Esegui lì il comando e inserisci lì eventuali credenziali. Torna in chat per verificare il risultato.",
            French: "Ouvrez {0} dans un autre terminal dans {1}. Exécutez-y la commande et saisissez-y les identifiants demandés. Revenez ici pour vérifier le résultat.",
            German: "Öffne {0} in einem anderen Terminal im Ordner {1}. Führe den Befehl dort aus und gib Zugangsdaten dort ein. Kehre zur Überprüfung hierher zurück.",
            Spanish: "Abre {0} en otra terminal en {1}. Ejecuta allí el comando e introduce allí tus credenciales. Vuelve aquí para verificar el resultado.",
            Vietnamese: "Mở {0} trong một terminal khác tại {1}. Chạy lệnh và nhập thông tin xác thực ở đó. Quay lại đây để kiểm tra kết quả."));
        entries.Add("Command.StopKey", new(
            English: "Esc to stop",
            Italian: "Esc per interrompere",
            French: "Échap pour arrêter",
            German: "Esc zum Stoppen",
            Spanish: "Esc para interrumpir",
            Vietnamese: "Esc để dừng"));
        entries.Add("Command.Stopping", new(
            English: "Stop requested · waiting for the process to exit",
            Italian: "Interruzione richiesta · attendo la chiusura del processo",
            French: "Arrêt demandé · en attente de la fin du processus",
            German: "Stopp angefordert · warte auf das Prozessende",
            Spanish: "Interrupción solicitada · esperando que termine el proceso",
            Vietnamese: "Đã yêu cầu dừng · đang chờ tiến trình kết thúc"));
        entries.Add("Command.NoOutputYet", new(
            English: "Running {0} · no output yet",
            Italian: "In esecuzione da {0} · ancora nessun output",
            French: "En cours depuis {0} · aucune sortie pour le moment",
            German: "Läuft seit {0} · bisher keine Ausgabe",
            Spanish: "En ejecución desde hace {0} · aún sin salida",
            Vietnamese: "Đã chạy {0} · chưa có đầu ra"));
        entries.Add("Command.Evidence", new(
            English: "Observed {0} · {1}",
            Italian: "Riga rilevata in {0} · {1}",
            French: "Ligne relevée dans {0} · {1}",
            German: "Ausgabe in {0} · {1}",
            Spanish: "Línea observada en {0} · {1}",
            Vietnamese: "Dòng ghi nhận ở {0} · {1}"));
        entries.Add("Command.Quiet", new(
            English: "Running {0} · last output {1} ago",
            Italian: "In esecuzione da {0} · ultimo output {1} fa",
            French: "En cours depuis {0} · dernière sortie il y a {1}",
            German: "Läuft seit {0} · letzte Ausgabe vor {1}",
            Spanish: "En ejecución desde hace {0} · última salida hace {1}",
            Vietnamese: "Đã chạy {0} · lần xuất gần nhất cách đây {1}"));
        entries.Add("Command.OutputTruncated", new(
            English: "The retained output is incomplete; first and last excerpts are used for AI analysis.",
            Italian: "L'output conservato è incompleto; per l'analisi AI vengono usati gli estratti iniziale e finale.",
            French: "La sortie conservée est incomplète ; les extraits initial et final servent à l'analyse IA.",
            German: "Die gespeicherte Ausgabe ist unvollständig; Anfang und Ende werden für die KI-Analyse verwendet.",
            Spanish: "La salida conservada está incompleta; se usan los extractos inicial y final para el análisis de IA.",
            Vietnamese: "Đầu ra được lưu không đầy đủ; phần đầu và cuối được dùng để phân tích AI."));
        entries.Add("Command.Preview", new(
            English: "Command preview",
            Italian: "Anteprima del comando",
            French: "Aperçu de la commande",
            German: "Befehlsvorschau",
            Spanish: "Vista previa del comando",
            Vietnamese: "Xem trước lệnh"));
        entries.Add("Command.Risk", new(
            English: "Risk score",
            Italian: "Punteggio rischio",
            French: "Score de risque",
            German: "Risikowert",
            Spanish: "Puntuación de riesgo",
            Vietnamese: "Điểm rủi ro"));
        entries.Add("Command.Risk.Critical", new(
            English: "CRITICAL",
            Italian: "CRITICO",
            French: "CRITIQUE",
            German: "KRITISCH",
            Spanish: "CRÍTICO",
            Vietnamese: "NGHIÊM TRỌNG"));
        entries.Add("Command.Risk.High", new(
            English: "HIGH",
            Italian: "ALTO",
            French: "ÉLEVÉ",
            German: "HOCH",
            Spanish: "ALTO",
            Vietnamese: "CAO"));
        entries.Add("Command.Risk.Low", new(
            English: "LOW",
            Italian: "BASSO",
            French: "FAIBLE",
            German: "NIEDRIG",
            Spanish: "BAJO",
            Vietnamese: "THẤP"));
        entries.Add("Command.Risk.Medium", new(
            English: "MEDIUM",
            Italian: "MEDIO",
            French: "MOYEN",
            German: "MITTEL",
            Spanish: "MEDIO",
            Vietnamese: "TRUNG BÌNH"));
        entries.Add("Command.Running", new(
            English: "Running the authorized command...",
            Italian: "Esecuzione del comando autorizzato...",
            French: "Exécution de la commande autorisée...",
            German: "Autorisierter Befehl wird ausgeführt...",
            Spanish: "Ejecutando el comando autorizado...",
            Vietnamese: "Đang chạy lệnh đã được cấp quyền..."));
        entries.Add("Command.SendOutput", new(
            English: "If executed, stdout/stderr may be stored locally and sent to OpenAI in the next turn.",
            Italian: "Se eseguiti, stdout/stderr possono essere salvati in locale e inviati a OpenAI nel turno successivo.",
            French: "En cas d'exécution, stdout/stderr peuvent être enregistrés localement et envoyés à OpenAI au tour suivant.",
            German: "Bei Ausführung können stdout/stderr lokal gespeichert und in der nächsten Runde an OpenAI gesendet werden.",
            Spanish: "Si se ejecuta, stdout/stderr puede guardarse localmente y enviarse a OpenAI en el siguiente turno.",
            Vietnamese: "Nếu chạy, stdout/stderr có thể được lưu cục bộ và gửi tới OpenAI ở lượt tiếp theo."));
        entries.Add("Command.Timeout", new(
            English: "timeout",
            Italian: "timeout",
            French: "délai dépassé",
            German: "Zeitüberschreitung",
            Spanish: "tiempo agotado",
            Vietnamese: "hết thời gian"));
        entries.Add("Command.Truncated", new(
            English: "Truncated",
            Italian: "Troncato",
            French: "Tronqué",
            German: "Gekürzt",
            Spanish: "Truncado",
            Vietnamese: "Đã cắt"));
        entries.Add("CommandMenu.Choose", new(
            English: "What would you like to do?",
            Italian: "Cosa vuoi fare?",
            French: "Que souhaitez-vous faire ?",
            German: "Was möchten Sie tun?",
            Spanish: "¿Qué quieres hacer?",
            Vietnamese: "Bạn muốn làm gì?"));
        entries.Add("CommandMenu.DigitHint", new(
            English: "Press a number from 0 to {0}; no Enter needed.",
            Italian: "Premi un numero da 0 a {0}; non serve Invio.",
            French: "Appuyez sur un chiffre de 0 à {0} ; inutile d'appuyer sur Entrée.",
            German: "Drücken Sie eine Ziffer von 0 bis {0}; die Eingabetaste ist nicht nötig.",
            Spanish: "Pulsa un número del 0 al {0}; no hace falta pulsar Intro.",
            Vietnamese: "Nhấn một số từ 0 đến {0}; không cần nhấn Enter."));
        entries.Add("CommandMenu.Hint", new(
            English: "Choose a command to review its exact text and risk.",
            Italian: "Scegli un comando per esaminarne il testo e il rischio.",
            French: "Choisissez une commande pour examiner son texte exact et son risque.",
            German: "Wähle einen Befehl, um Wortlaut und Risiko zu prüfen.",
            Spanish: "Elige un comando para revisar su texto y riesgo.",
            Vietnamese: "Chọn một lệnh để xem nội dung chính xác và mức rủi ro."));
        entries.Add("CommandMenu.InvalidNumber", new(
            English: "Choose a number from 0 to {0}.",
            Italian: "Scegli un numero da 0 a {0}.",
            French: "Choisissez un nombre de 0 à {0}.",
            German: "Wählen Sie eine Zahl von 0 bis {0}.",
            Spanish: "Elige un número del 0 al {0}.",
            Vietnamese: "Chọn một số từ 0 đến {0}."));
        entries.Add("CommandMenu.None", new(
            English: "Do not execute commands",
            Italian: "Non eseguire comandi",
            French: "Ne pas exécuter de commandes",
            German: "Keine Befehle ausführen",
            Spanish: "No ejecutar comandos",
            Vietnamese: "Không chạy lệnh nào"));
        entries.Add("CommandMenu.NumberHint", new(
            English: "Type a number from 0 to {0}, then press Enter.",
            Italian: "Digita un numero da 0 a {0}, poi premi Invio.",
            French: "Saisissez un nombre de 0 à {0}, puis appuyez sur Entrée.",
            German: "Geben Sie eine Zahl von 0 bis {0} ein und drücken Sie die Eingabetaste.",
            Spanish: "Escribe un número del 0 al {0} y pulsa Intro.",
            Vietnamese: "Nhập một số từ 0 đến {0}, rồi nhấn Enter."));
        entries.Add("CommandMenu.RunLabel", new(
            "Run · {0}", "Esegui · {0}", "Exécuter · {0}", "Ausführen · {0}", "Ejecutar · {0}", "Chạy · {0}"));
        entries.Add("CommandMenu.Title", new(
            English: "Suggested next step",
            Italian: "Prossimo passo suggerito",
            French: "Étape suivante suggérée",
            German: "Vorgeschlagener nächster Schritt",
            Spanish: "Siguiente paso sugerido",
            Vietnamese: "Bước tiếp theo được gợi ý"));
        entries.Add("Risk.Advisory", new(
            English: "The AI review is advisory: inspect the command yourself.",
            Italian: "La revisione AI è consultiva: controlla comunque il comando.",
            French: "L'avis de l'IA est consultatif : vérifiez vous-même la commande.",
            German: "Die KI-Prüfung dient als Hinweis: Prüfen Sie den Befehl selbst.",
            Spanish: "La revisión de IA es orientativa: comprueba el comando.",
            Vietnamese: "Đánh giá AI chỉ để tham khảo: hãy tự kiểm tra lệnh."));
        entries.Add("Risk.Critical", new(
            English: "Destructive, shutdown, or broad-scope operations were detected.",
            Italian: "Sono state rilevate operazioni distruttive, di arresto o ad ampio raggio.",
            French: "Des opérations destructrices, d'arrêt ou de grande portée ont été détectées.",
            German: "Destruktive Vorgänge, Herunterfahren oder weitreichende Eingriffe wurden erkannt.",
            Spanish: "Se detectaron operaciones destructivas, de apagado o de amplio alcance.",
            Vietnamese: "Phát hiện thao tác phá hủy, tắt máy hoặc ảnh hưởng diện rộng."));
        entries.Add("Risk.Description", new(
            English: "{0}\n\nThe command is awaiting approval.",
            Italian: "{0}\n\nIl comando è in attesa di conferma.",
            French: "{0}\n\nLa commande attend votre confirmation.",
            German: "{0}\n\nDer Befehl wartet auf Bestätigung.",
            Spanish: "{0}\n\nEl comando está pendiente de confirmación.",
            Vietnamese: "{0}\n\nLệnh đang chờ xác nhận."));
        entries.Add("Risk.High", new(
            English: "File, repository, service, or system-configuration changes were detected.",
            Italian: "Sono state rilevate modifiche a file, repository, servizi o configurazione di sistema.",
            French: "Des modifications de fichiers, dépôts, services ou paramètres système ont été détectées.",
            German: "Änderungen an Dateien, Repositorys, Diensten oder der Systemkonfiguration wurden erkannt.",
            Spanish: "Se detectaron cambios en archivos, repositorios, servicios o configuración del sistema.",
            Vietnamese: "Phát hiện thay đổi tệp, kho mã, dịch vụ hoặc cấu hình hệ thống."));
        entries.Add("Risk.LocalWins", new(
            English: "The more conservative local rule overrode the AI score.",
            Italian: "La regola locale più prudente ha prevalso sul punteggio AI.",
            French: "La règle locale plus prudente a prévalu sur le score de l'IA.",
            German: "Die vorsichtigere lokale Regel hatte Vorrang vor der KI-Bewertung.",
            Spanish: "La regla local más prudente prevaleció sobre la puntuación de IA.",
            Vietnamese: "Quy tắc cục bộ thận trọng hơn được ưu tiên hơn điểm AI."));
        entries.Add("Risk.Low", new(
            English: "The command appears primarily diagnostic or read-only.",
            Italian: "Il comando appare prevalentemente diagnostico o in sola lettura.",
            French: "La commande semble principalement diagnostique ou en lecture seule.",
            German: "Der Befehl scheint hauptsächlich zur Diagnose oder zum Lesen zu dienen.",
            Spanish: "El comando parece principalmente de diagnóstico o de solo lectura.",
            Vietnamese: "Lệnh có vẻ chủ yếu dùng để chẩn đoán hoặc chỉ đọc."));
        entries.Add("Risk.Medium", new(
            English: "Network, installation, or process-launch activity was detected.",
            Italian: "Sono state rilevate attività di rete, installazione o avvio di processi.",
            French: "Des activités réseau, d'installation ou de lancement de processus ont été détectées.",
            German: "Netzwerkaktivität, Installation oder Prozessstart wurde erkannt.",
            Spanish: "Se detectó actividad de red, instalación o inicio de procesos.",
            Vietnamese: "Phát hiện hoạt động mạng, cài đặt hoặc khởi chạy tiến trình."));
        entries.Add("Risk.Unavailable", new(
            English: "AI review unavailable; showing the local assessment.",
            Italian: "Revisione AI non disponibile; è mostrata la valutazione locale.",
            French: "Avis de l'IA indisponible ; affichage de l'évaluation locale.",
            German: "KI-Prüfung nicht verfügbar; die lokale Bewertung wird angezeigt.",
            Spanish: "Revisión de IA no disponible; se muestra la evaluación local.",
            Vietnamese: "Đánh giá AI không khả dụng; hiển thị đánh giá cục bộ."));
        entries.Add("Risk.Unknown", new(
            English: "The command may change system state; verify its arguments and path.",
            Italian: "Il comando può modificare lo stato del sistema; verifica argomenti e percorso.",
            French: "La commande peut modifier le système ; vérifiez ses arguments et son chemin.",
            German: "Der Befehl kann den Systemzustand ändern; prüfen Sie Argumente und Pfad.",
            Spanish: "El comando puede modificar el sistema; comprueba argumentos y ruta.",
            Vietnamese: "Lệnh có thể thay đổi trạng thái hệ thống; kiểm tra đối số và đường dẫn."));
    }

    #endregion
}
