// SPDX-License-Identifier: MIT
namespace HelpMe.Services;

/// <summary>Provides shell selection and preview text in all supported languages.</summary>
internal static partial class UiTextCatalog
{
    /// <summary>Adds shell usage, ambiguity, and preview labels.</summary>
    private static void AddShellEntries(Dictionary<string, LocalizedText> entries)
    {
        entries.Add("Shell.Setting", new("Command shell", "Shell dei comandi", "Shell des commandes", "Befehls-Shell", "Shell de comandos", "Shell chạy lệnh"));
        entries.Add("Shell.PathUnavailable", new(
            "Run PATH integration directly from Bash, PowerShell, Zsh, or Fish so HelpMe can identify the profile to preview.",
            "Avvia l’integrazione PATH direttamente da Bash, PowerShell, Zsh o Fish: HelpMe potrà mostrarti il profilo da modificare.",
            "Lancez l’intégration PATH directement depuis Bash, PowerShell, Zsh ou Fish pour identifier le profil à prévisualiser.",
            "Starte die PATH-Integration direkt aus Bash, PowerShell, Zsh oder Fish, damit HelpMe das Profil anzeigen kann.",
            "Inicia la integración PATH directamente desde Bash, PowerShell, Zsh o Fish para identificar el perfil que se mostrará.",
            "Chạy tích hợp PATH trực tiếp từ Bash, PowerShell, Zsh hoặc Fish để HelpMe xác định hồ sơ cần xem trước."));
        entries.Add("Shell.Auto", new("Auto", "Automatica", "Automatique", "Automatisch", "Automática", "Tự động"));
        entries.Add("Shell.PowerShell", new("PowerShell", "PowerShell", "PowerShell", "PowerShell", "PowerShell", "PowerShell"));
        entries.Add("Shell.Bash", new("Bash", "Bash", "Bash", "Bash", "Bash", "Bash"));
        entries.Add("Shell.Cmd", new(
            "CMD · copy only",
            "CMD · solo copia",
            "CMD · copie seule",
            "CMD · nur kopieren",
            "CMD · solo copiar",
            "CMD · chỉ sao chép"));
        entries.Add("Shell.Current", new(
            "Active shell: {0}. Choose with /shell {1}.",
            "Interprete attivo: {0}. Scegli con /shell {1}.",
            "Interpréteur actif : {0}. Choisissez avec /shell {1}.",
            "Aktive Shell: {0}. Auswahl mit /shell {1}.",
            "Intérprete activo: {0}. Elige con /shell {1}.",
            "Shell hiện tại: {0}. Chọn bằng /shell {1}."));
        entries.Add("Shell.ChatHelp", new(
            "Show or change the shell for this conversation.",
            "Mostra o cambia l’interprete di questa chat.",
            "Afficher ou changer l’interpréteur de cette conversation.",
            "Shell für diesen Chat anzeigen oder wechseln.",
            "Muestra o cambia el intérprete de esta conversación.",
            "Xem hoặc đổi shell cho cuộc trò chuyện này."));
        entries.Add("Shell.CopyOnly", new(
            "CMD commands are ready to copy. Run them in Command Prompt.",
            "Puoi copiare i comandi CMD ed eseguirli nel Prompt dei comandi.",
            "Copiez les commandes CMD pour les lancer dans l’invite de commandes.",
            "CMD-Befehle kopieren und in der Eingabeaufforderung ausführen.",
            "Copia los comandos CMD y ejecútalos en el símbolo del sistema.",
            "Sao chép lệnh CMD rồi chạy trong Command Prompt."));
        entries.Add("Shell.CopyLabel", new(
            "Copy: {0}",
            "Copia: {0}",
            "Copier : {0}",
            "Kopieren: {0}",
            "Copiar: {0}",
            "Sao chép: {0}"));
        entries.Add("Shell.SettingHelp", new(
            "Auto uses PowerShell on Windows and detects the caller on Linux. Windows also supports native Git Bash when installed and CMD for copying. Switch with /shell.",
            "Automatica usa PowerShell su Windows e rileva la shell chiamante su Linux. Su Windows puoi scegliere anche Git Bash, se presente, o CMD per copiare i comandi. Cambia con /shell.",
            "Auto utilise PowerShell sous Windows et détecte le shell appelant sous Linux. Windows propose aussi Git Bash s’il est installé et CMD pour la copie. Changez avec /shell.",
            "Auto nutzt PowerShell unter Windows und erkennt die aufrufende Shell unter Linux. Unter Windows stehen auch installiertes Git Bash und CMD zum Kopieren bereit. Wechsel mit /shell.",
            "Auto usa PowerShell en Windows y detecta el intérprete de origen en Linux. Windows también ofrece Git Bash si está instalado y CMD para copiar. Cambia con /shell.",
            "Tự động dùng PowerShell trên Windows và nhận diện shell gọi trên Linux. Windows cũng hỗ trợ Git Bash nếu đã cài và CMD để sao chép. Đổi bằng /shell."));
        entries.Add("Shell.Help", new(
            "Set the shell for this launch. Windows supports pwsh, native Git Bash when installed, and cmd for copying. Linux supports bash and pwsh. Use auto for detection.",
            "Scegli la shell per questo avvio. Windows offre pwsh, Git Bash se presente e cmd per copiare. Linux offre bash e pwsh. Usa auto per il rilevamento.",
            "Choisissez le shell pour ce lancement. Windows propose pwsh, Git Bash s’il est installé et cmd pour la copie. Linux propose bash et pwsh. Utilisez auto pour la détection.",
            "Shell für diesen Start wählen. Windows unterstützt pwsh, installiertes Git Bash und cmd zum Kopieren. Linux unterstützt bash und pwsh. auto aktiviert die Erkennung.",
            "Elige el intérprete para este inicio. Windows admite pwsh, Git Bash si está instalado y cmd para copiar. Linux admite bash y pwsh. Usa auto para la detección.",
            "Chọn shell cho lần chạy này. Windows hỗ trợ pwsh, Git Bash nếu đã cài và cmd để sao chép. Linux hỗ trợ bash và pwsh. Dùng auto để tự nhận diện."));
        entries.Add("Shell.Usage", new(
            "Use --shell once with auto, pwsh, bash, or cmd. Run /shell in chat to list choices for this host.",
            "Usa --shell una volta con auto, pwsh, bash o cmd. Digita /shell in chat per vedere le scelte su questa macchina.",
            "Utilisez --shell une fois avec auto, pwsh, bash ou cmd. Tapez /shell dans la conversation pour afficher les choix disponibles ici.",
            "--shell einmal mit auto, pwsh, bash oder cmd verwenden. /shell im Chat zeigt die Auswahl auf diesem Rechner.",
            "Usa --shell una vez con auto, pwsh, bash o cmd. Escribe /shell en el chat para ver las opciones de este equipo.",
            "Dùng --shell một lần với auto, pwsh, bash hoặc cmd. Gõ /shell trong chat để xem các lựa chọn trên máy này."));
        entries.Add("Shell.Choose", new(
            "Choose a shell available on this host with /shell or --shell. On Windows, bash requires native Git Bash and cmd provides commands to copy. On Linux select bash or pwsh.",
            "Scegli una shell disponibile con /shell o --shell. Su Windows bash richiede Git Bash e cmd prepara comandi da copiare. Su Linux scegli bash o pwsh.",
            "Choisissez un shell disponible avec /shell ou --shell. Sous Windows, bash nécessite Git Bash et cmd prépare des commandes à copier. Sous Linux, choisissez bash ou pwsh.",
            "Mit /shell oder --shell eine verfügbare Shell wählen. Unter Windows benötigt bash Git Bash. cmd liefert Befehle zum Kopieren. Unter Linux bash oder pwsh wählen.",
            "Elige un intérprete disponible con /shell o --shell. En Windows, bash necesita Git Bash y cmd prepara comandos para copiar. En Linux elige bash o pwsh.",
            "Chọn shell khả dụng bằng /shell hoặc --shell. Trên Windows, bash cần Git Bash, còn cmd tạo lệnh để sao chép. Trên Linux, chọn bash hoặc pwsh."));
        entries.Add("Shell.Preview", new("Command shell: {0}", "Shell del comando: {0}",
            "Shell de la commande : {0}", "Befehls-Shell: {0}", "Shell del comando: {0}", "Shell của lệnh: {0}"));
    }
}
