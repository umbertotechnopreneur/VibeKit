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

    /// <summary>Adds the complete six-language errors UI catalog.</summary>
    private static void AddErrorsEntries(Dictionary<string, LocalizedText> entries)
    {
        entries.Add("Error.ApiKeyMissing", new(
            English: "The environment variable {0} is missing or invalid.",
            Italian: "La variabile ambiente {0} è mancante o non valida.",
            French: "La variable d'environnement {0} est absente ou invalide.",
            German: "Die Umgebungsvariable {0} fehlt oder ist ungültig.",
            Spanish: "La variable de entorno {0} falta o no es válida.",
            Vietnamese: "Biến môi trường {0} bị thiếu hoặc không hợp lệ."));
        entries.Add("Error.InteractiveRequired", new(
            English: "This command requires an interactive terminal.",
            Italian: "Questo comando richiede un terminale interattivo.",
            French: "Cette commande nécessite un terminal interactif.",
            German: "Dieser Befehl benötigt ein interaktives Terminal.",
            Spanish: "Este comando requiere un terminal interactivo.",
            Vietnamese: "Lệnh này cần terminal tương tác."));
        entries.Add("Error.UnsupportedDatabaseSchema", new(
            "HelpMe cannot open this local database. It uses schema version {0} and this build requires version {1}.",
            "HelpMe non può aprire questo database locale. Lo schema è alla versione {0} e questa build richiede la versione {1}.",
            "HelpMe ne peut pas ouvrir cette base de données locale. Le schéma est en version {0} et cette build exige la version {1}.",
            "HelpMe kann diese lokale Datenbank nicht öffnen. Das Schema hat Version {0}, diese Build benötigt Version {1}.",
            "HelpMe no puede abrir esta base de datos local. El esquema tiene la versión {0} y esta compilación requiere la versión {1}.",
            "HelpMe không thể mở cơ sở dữ liệu cục bộ này. Lược đồ có phiên bản {0} và bản dựng này yêu cầu phiên bản {1}."));
        entries.Add("Error.KeyRestartRequired", new(
            English: "If you recently changed the key, fully close and reopen the terminal application before trying again (including the IDE for an integrated terminal).",
            Italian: "Se hai modificato recentemente la chiave, chiudi completamente e riapri l'applicazione del terminale prima di riprovare (anche l'IDE se usi un terminale integrato).",
            French: "Si vous avez récemment modifié la clé, fermez complètement puis rouvrez l’application du terminal avant de réessayer (y compris l’IDE pour un terminal intégré).",
            German: "Wenn Sie den Schlüssel kürzlich geändert haben, schließen Sie die Terminalanwendung vollständig und öffnen Sie sie erneut, bevor Sie es noch einmal versuchen (bei einem integrierten Terminal auch die IDE).",
            Spanish: "Si has cambiado la clave recientemente, cierra por completo y vuelve a abrir la aplicación del terminal antes de volver a intentarlo (también el IDE si usas un terminal integrado).",
            Vietnamese: "Nếu bạn vừa thay đổi khóa, hãy đóng hoàn toàn rồi mở lại ứng dụng terminal trước khi thử lại (bao gồm cả IDE nếu dùng terminal tích hợp)."));
        entries.Add("Error.PromptMissing", new(
            English: "Prompt resource '{0}' was not found.",
            Italian: "Risorsa prompt '{0}' non trovata.",
            French: "La ressource de prompt '{0}' est introuvable.",
            German: "Prompt-Ressource '{0}' wurde nicht gefunden.",
            Spanish: "No se encontró el recurso de prompt '{0}'.",
            Vietnamese: "Không tìm thấy tài nguyên prompt '{0}'."));
        entries.Add("Error.RequestFailed", new(
            English: "OpenAI request failed: {0}",
            Italian: "Richiesta OpenAI fallita: {0}",
            French: "La requête OpenAI a échoué : {0}",
            German: "OpenAI-Anfrage fehlgeschlagen: {0}",
            Spanish: "La solicitud de OpenAI falló: {0}",
            Vietnamese: "Yêu cầu OpenAI thất bại: {0}"));
        entries.Add("Error.SetupRequired", new(
            English: "Run --setup before using AI commands.",
            Italian: "Esegui --setup prima di usare i comandi AI.",
            French: "Exécutez --setup avant les commandes IA.",
            German: "Vor KI-Befehlen --setup ausführen.",
            Spanish: "Ejecuta --setup antes de usar comandos de IA.",
            Vietnamese: "Hãy chạy --setup trước khi dùng lệnh AI."));
    }

    #endregion
}
