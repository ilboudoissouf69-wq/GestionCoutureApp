using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using DriveData = Google.Apis.Drive.v3.Data;
using Google.Apis.Services;
using Google.Apis.Util.Store;
using GestionCoutureApp.Helpers;
using Microsoft.Extensions.Logging;

namespace GestionCoutureApp.Services
{
    /// <summary>
    /// Sauvegarde Google Drive (Option A — wa.me style, gratuit).
    ///
    /// Ce que fait ce service :
    ///  1. Crée un .zip horodaté contenant la DB SQLite + le dossier photos compressées.
    ///  2. Recherche (ou crée) un dossier "Retouche Choco Backups" dans le Drive de l'utilisateur.
    ///  3. Uploade le .zip dans ce dossier Drive.
    ///  4. Conserve les 10 derniers backups Drive (rotation automatique).
    ///
    /// Authentification : OAuth2 via client_secret.json (installé à la racine du projet
    /// et copié dans le dossier de sortie). Le token est mis en cache dans
    /// %LOCALAPPDATA%\GestionCoutureApp\DriveToken\ après le premier consentement.
    /// </summary>
    public class GoogleDriveBackupService
    {
        private const int MaxBackupsDrive = 10;
        private static string NomDossierDrive =>
            Environment.GetEnvironmentVariable("GESTIONCOUTUREAPP_DRIVE_BACKUP_FOLDER")
            ?? "Retouche Choco Backups";
        private const string MimeZip = "application/zip";
        private const string MimeDossier = "application/vnd.google-apps.folder";
        private const string CleEmpreinteSauvegarde = "contentSha256";

        private readonly ILogger<GoogleDriveBackupService> _logger;
        private readonly IParametresService _parametresService;

        // Dernier statut — lu par ParametresView pour la pastille
        public string StatutDerniereSync { get; private set; } = "Jamais synchronisé";
        public DateTime? DateDerniereSync { get; private set; }
        public bool DerniereSyncReussie { get; private set; } = false;

        public GoogleDriveBackupService(
            ILogger<GoogleDriveBackupService> logger,
            IParametresService parametresService)
        {
            _logger = logger;
            _parametresService = parametresService;
        }

        // ==================================================================
        // Point d'entrée principal — appelé manuellement ou à la fermeture
        // ==================================================================
        public async Task<bool> SauvegarderAsync(IProgress<string>? progression = null)
        {
            string? cheminZip = null;
            try
            {
                progression?.Report("Connexion à Google Drive…");
                var driveService = await ObtenirServiceDriveAsync();

                // Valider l'accès à Drive avant de créer une archive volumineuse.
                progression?.Report("Préparation de l'archive…");
                bool compresserPhotos = await _parametresService.ObtenirCompresserPhotos();
                cheminZip = await CreerArchiveAsync(compresserPhotos);
                string nomZip = Path.GetFileName(cheminZip);

                progression?.Report("Recherche du dossier Drive…");

                // 3. Trouver ou créer le dossier Drive
                string idDossier = await ObtenirOuCreerDossierAsync(driveService);

                // Comparer le contenu réel des fichiers, sans tenir compte des
                // horodatages ZIP qui changent à chaque génération.
                progression?.Report("Vérification des modifications…");
                string empreinte = await CalculerEmpreinteArchiveAsync(cheminZip);
                if (await SauvegardeIdentiqueExisteAsync(driveService, idDossier, empreinte))
                {
                    StatutDerniereSync  = "✅ Déjà à jour — aucune modification";
                    DateDerniereSync    = DateTime.Now;
                    DerniereSyncReussie = true;
                    _logger.LogInformation("Sauvegarde ignorée : le contenu existe déjà sur Drive.");
                    progression?.Report("✅ Déjà à jour : aucune nouvelle sauvegarde envoyée.");
                    return true;
                }

                progression?.Report($"Upload de {nomZip}…");

                // 4. Upload
                await UploaderFichierAsync(driveService, idDossier, cheminZip, nomZip, empreinte);

                progression?.Report("Nettoyage des anciens backups Drive…");

                // 5. Rotation
                await SupprimerAnciensBackupsAsync(driveService, idDossier);

                StatutDerniereSync   = "✅ Synchronisé";
                DateDerniereSync     = DateTime.Now;
                DerniereSyncReussie  = true;

                _logger.LogInformation("Backup Google Drive réussi : {Nom}", nomZip);
                progression?.Report("✅ Sauvegarde Google Drive terminée !");
                return true;
            }
            catch (Exception ex)
            {
                StatutDerniereSync  = "❌ Échec : " + ex.Message;
                DerniereSyncReussie = false;
                _logger.LogError(ex, "Échec backup Google Drive");
                progression?.Report("❌ Erreur : " + ex.Message);
                return false;
            }
            finally
            {
                if (cheminZip != null)
                {
                    try { File.Delete(cheminZip); } catch { /* nettoyage non bloquant */ }
                }
            }
        }

        // ==================================================================
        // Création de l'archive .zip (DB + photos)
        // ==================================================================
        private async Task<string> CreerArchiveAsync(bool compresserPhotos)
        {
            string horodatage = DateTime.Now.ToString("yyyy-MM-dd_HHmm");
            string nomZip     = $"Backup_RetoucheChoco_{horodatage}.zip";
            string cheminZip  = Path.Combine(Path.GetTempPath(), nomZip);

            if (File.Exists(cheminZip)) File.Delete(cheminZip);

            string? dossierPhotosTemp = null;
            try
            {
                await Task.Run(() =>
                {
                    using var archive = ZipFile.Open(cheminZip, ZipArchiveMode.Create);

                // DB SQLite (VACUUM INTO dans un fichier temp pour cohérence)
                string dbSource = AppPaths.CheminBaseDeDonnees;
                if (File.Exists(dbSource))
                {
                    string dbTemp = dbSource + ".backup_temp";
                    try
                    {
                        using var conn = new Microsoft.Data.Sqlite.SqliteConnection(
                            $"Data Source={dbSource};Cache=Shared");
                        conn.Open();
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "VACUUM INTO $dest";
                        cmd.Parameters.AddWithValue("$dest", dbTemp);
                        cmd.ExecuteNonQuery();
                        archive.CreateEntryFromFile(dbTemp, "gestion_couture.db",
                            CompressionLevel.Optimal);
                    }
                    finally
                    {
                        try { File.Delete(dbTemp); } catch { }
                    }
                }

                // Dossier photos
                string dossierPhotos = AppPaths.DossierPhotos;
                if (Directory.Exists(dossierPhotos))
                {
                    string[] photos = Directory.GetFiles(dossierPhotos, "*.*", SearchOption.AllDirectories);
                    if (compresserPhotos && photos.Length > 0)
                    {
                        dossierPhotosTemp = Path.Combine(Path.GetTempPath(),
                            "GestionCoutureApp_BackupPhotos_" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(dossierPhotosTemp);
                    }

                    for (int i = 0; i < photos.Length; i++)
                    {
                        string photo = photos[i];
                        string relatif = Path.GetRelativePath(
                            Path.GetDirectoryName(dossierPhotos)!, photo);
                        string nomEntree = "photos/" + Path.GetFileName(photo);

                        if (!compresserPhotos || dossierPhotosTemp == null)
                        {
                            archive.CreateEntryFromFile(photo, nomEntree, CompressionLevel.Fastest);
                            continue;
                        }

                        // La copie temporaire est compressée ; l'original local reste intact.
                        string photoOptimisee = Path.Combine(
                            dossierPhotosTemp, $"{i:D8}{Path.GetExtension(photo)}");
                        try
                        {
                            PhotoCompressor.CompresserPourSauvegarde(photo, photoOptimisee);
                            var sourceInfo = new FileInfo(photo);
                            var copieInfo = new FileInfo(photoOptimisee);
                            string cheminAArchiver = copieInfo.Length > 0 && copieInfo.Length < sourceInfo.Length
                                ? photoOptimisee
                                : photo;
                            archive.CreateEntryFromFile(cheminAArchiver, nomEntree, CompressionLevel.Fastest);
                        }
                        catch (Exception ex)
                        {
                            // Un fichier non image/non pris en charge ne bloque pas la sauvegarde.
                            _logger.LogDebug(ex, "Photo non recompressée pour la sauvegarde : {Photo}", relatif);
                            archive.CreateEntryFromFile(photo, nomEntree, CompressionLevel.Fastest);
                        }
                        finally
                        {
                            try { if (File.Exists(photoOptimisee)) File.Delete(photoOptimisee); } catch { }
                        }
                    }
                }
                });

                return cheminZip;
            }
            catch
            {
                try { File.Delete(cheminZip); } catch { }
                throw;
            }
            finally
            {
                if (dossierPhotosTemp != null)
                {
                    try { Directory.Delete(dossierPhotosTemp, recursive: true); } catch { }
                }
            }
        }

        // ==================================================================
        // Authentification Google OAuth2
        // ==================================================================
        private static async Task<DriveService> ObtenirServiceDriveAsync()
        {
            // IMPORTANT : client_secret.json ne doit JAMAIS être commité dans le dépôt Git.
            // Pour des raisons de sécurité, il doit être placé manuellement dans :
            // %LOCALAPPDATA%\GestionCoutureApp\client_secret.json
            // Le fichier est déjà ignoré par .gitignore.
            
            string? secretConfigure = Environment.GetEnvironmentVariable("GESTIONCOUTUREAPP_DRIVE_CLIENT_SECRET");
            string[] candidats = {
                secretConfigure ?? string.Empty,
                Path.Combine(AppPaths.DossierApplication, "client_secret.json"), // Priorité : %LOCALAPPDATA%
                Path.Combine(AppContext.BaseDirectory, "client_secret.json"),    // Fallback : dossier exécutable
                "client_secret.json"                                            // Dernier recours : dossier courant
            };

            string? cheminSecret = candidats.FirstOrDefault(File.Exists);
            if (cheminSecret == null)
                throw new FileNotFoundException(
                    "client_secret.json introuvable.\n\n" +
                    "Pour activer la sauvegarde Google Drive :\n" +
                    "1. Téléchargez votre fichier client_secret.json depuis Google Cloud Console\n" +
                    "2. Placez-le dans : " + AppPaths.DossierApplication + "\n" +
                    "3. Relancez l'application\n\n" +
                    "Ce fichier ne doit JAMAIS être commité dans le dépôt Git pour des raisons de sécurité.");

            string dossierToken = AppPaths.DossierJetonsDrive;
            Directory.CreateDirectory(dossierToken);

            UserCredential credential;
            using (var stream = new FileStream(cheminSecret, FileMode.Open, FileAccess.Read))
            {
                credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                    GoogleClientSecrets.FromStream(stream).Secrets,
                    new[] { DriveService.Scope.DriveFile },
                    "retouchechoco_boss",
                    CancellationToken.None,
                    new FileDataStore(dossierToken, true));
            }

            return new DriveService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName       = "Retouche Choco Backup"
            });
        }

        // ==================================================================
        // Dossier Drive
        // ==================================================================
        private static async Task<string> ObtenirOuCreerDossierAsync(DriveService service)
        {
            // Chercher le dossier existant
            var req = service.Files.List();
            req.Q          = $"name='{NomDossierDrive}' and mimeType='{MimeDossier}' and trashed=false";
            req.Fields     = "files(id,name)";
            req.Spaces     = "drive";
            var resultat   = await req.ExecuteAsync();

            if (resultat.Files.Count > 0)
                return resultat.Files[0].Id;

            // Créer le dossier
            var meta = new DriveData.File
            {
                Name     = NomDossierDrive,
                MimeType = MimeDossier
            };
            var cree = await service.Files.Create(meta).ExecuteAsync();
            return cree.Id;
        }

        // ==================================================================
        // Upload
        // ==================================================================
        private static async Task UploaderFichierAsync(
            DriveService service, string idDossier, string cheminZip, string nomZip, string empreinte)
        {
            var meta = new DriveData.File
            {
                Name    = nomZip,
                Parents = new List<string> { idDossier },
                AppProperties = new Dictionary<string, string>
                {
                    [CleEmpreinteSauvegarde] = empreinte
                }
            };

            using var stream = new FileStream(cheminZip, FileMode.Open, FileAccess.Read);
            var upload = service.Files.Create(meta, stream, MimeZip);
            upload.Fields = "id,name";
            var result = await upload.UploadAsync();

            if (result.Status == Google.Apis.Upload.UploadStatus.Failed)
                throw new Exception("Upload échoué : " + result.Exception?.Message);
        }

        /// <summary>
        /// Empreinte des noms et contenus non compressés des entrées ZIP.
        /// Les horodatages de l'archive sont exclus afin qu'une archive identique
        /// reçoive la même empreinte à chaque synchronisation.
        /// </summary>
        private static Task<string> CalculerEmpreinteArchiveAsync(string cheminZip) => Task.Run(() =>
        {
            using var empreinte = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            empreinte.AppendData(Encoding.UTF8.GetBytes("GestionCoutureBackup-v1\0"));
            using var archive = ZipFile.OpenRead(cheminZip);

            foreach (var entree in archive.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                byte[] nom = Encoding.UTF8.GetBytes(entree.FullName);
                empreinte.AppendData(nom);
                empreinte.AppendData(new byte[] { 0 });
                empreinte.AppendData(BitConverter.GetBytes(entree.Length));

                using var contenu = entree.Open();
                byte[] buffer = new byte[64 * 1024];
                int lus;
                while ((lus = contenu.Read(buffer, 0, buffer.Length)) > 0)
                    empreinte.AppendData(buffer, 0, lus);
            }

            return Convert.ToHexString(empreinte.GetHashAndReset());
        });

        private static async Task<bool> SauvegardeIdentiqueExisteAsync(
            DriveService service, string idDossier, string empreinte)
        {
            var requete = service.Files.List();
            requete.Q = $"'{idDossier}' in parents and name contains 'Backup_RetoucheChoco' and trashed=false";
            requete.Fields = "nextPageToken,files(id,name,appProperties)";
            requete.PageSize = 100;
            requete.Spaces = "drive";

            do
            {
                var resultat = await requete.ExecuteAsync();
                if (resultat.Files?.Any(f =>
                        f.AppProperties != null &&
                        f.AppProperties.TryGetValue(CleEmpreinteSauvegarde, out string? empreinteExistante) &&
                        string.Equals(empreinteExistante, empreinte, StringComparison.Ordinal)) == true)
                    return true;

                requete.PageToken = resultat.NextPageToken;
            }
            while (!string.IsNullOrEmpty(requete.PageToken));

            return false;
        }

        // ==================================================================
        // Rotation — conserve les MaxBackupsDrive derniers fichiers
        // ==================================================================
        private static async Task SupprimerAnciensBackupsAsync(DriveService service, string idDossier)
        {
            var req    = service.Files.List();
            req.Q      = $"'{idDossier}' in parents and name contains 'Backup_RetoucheChoco' and trashed=false";
            req.Fields = "files(id,name,createdTime)";
            req.OrderBy = "createdTime desc";
            var res    = await req.ExecuteAsync();

            var anciens = res.Files.Skip(MaxBackupsDrive).ToList();
            foreach (var f in anciens)
                await service.Files.Delete(f.Id).ExecuteAsync();
        }
    }
}
