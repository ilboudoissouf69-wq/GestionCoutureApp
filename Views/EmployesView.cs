using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using GestionCoutureApp.Data;
using GestionCoutureApp.Models;
using GestionCoutureApp.Services;
using GestionCoutureApp.Helpers;

namespace GestionCoutureApp.Views
{
    public partial class EmployesView : Page
    {
        private readonly ApplicationDbContext _context;
        private Employe? _employeSelectionne;
        
        // ✅ Protection contre double-clic
        private bool _enCoursEnregistrement = false;
        private bool _enCoursModification = false;

        public EmployesView()
        {
            // Défense en profondeur : cette vue ne doit être accessible qu'au Boss,
            // indépendamment du fait que MainWindow ait ou non déjà filtré l'accès.
            var authService = App.Services.GetRequiredService<IAuthService>();
            if (authService.UtilisateurConnecte?.Role != "Boss")
                throw new UnauthorizedAccessException("Accès réservé au Boss.");

            InitializeComponent();

            // Contexte propre à cet écran, cree via la factory et libere quand
            // on quitte l'ecran (voir Unloaded ci-dessous). Corrige l'ancien
            // DbContext partage "Singleton" sur toute l'application.
            var contextFactory = App.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
            _context = contextFactory.CreateDbContext();
            Unloaded += (s, e) => _context.Dispose();

            ChargerEmployes();
        }

        // ------------------------------------------------------------------
        // Charger la liste
        // ------------------------------------------------------------------
        private void ChargerEmployes()
        {
            var liste = _context.Employes
                .OrderBy(e => e.Nom)
                .Select(e => new
                {
                    e.IdEmploye,
                    NomComplet = e.Nom + " " + e.Prenom,
                    e.Identifiant,
                    e.Role,
                    e.Statut
                })
                .ToList();

            GridEmployes.ItemsSource = null;
            GridEmployes.ItemsSource = liste;
        }

        // ------------------------------------------------------------------
        // Recherche
        // ------------------------------------------------------------------
        private void TxtRecherche_TextChanged(object sender, TextChangedEventArgs e)
        {
            string terme = TxtRecherche.Text.Trim().ToLower();
            if (string.IsNullOrEmpty(terme))
            {
                ChargerEmployes();
                return;
            }

            var liste = _context.Employes
                .Where(e => e.Nom.ToLower().Contains(terme) ||
                            e.Prenom.ToLower().Contains(terme) ||
                            e.Identifiant.ToLower().Contains(terme))
                .Select(e => new
                {
                    e.IdEmploye,
                    NomComplet = e.Nom + " " + e.Prenom,
                    e.Identifiant,
                    e.Role,
                    e.Statut
                })
                .ToList();

            GridEmployes.ItemsSource = null;
            GridEmployes.ItemsSource = liste;
        }

        // ------------------------------------------------------------------
        // Sélection dans la grille
        // ------------------------------------------------------------------
        private void GridEmployes_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridEmployes.SelectedItem == null) return;

            dynamic item = GridEmployes.SelectedItem;
            int id = (int)item.IdEmploye;

            _employeSelectionne = _context.Employes.FirstOrDefault(emp => emp.IdEmploye == id);
            if (_employeSelectionne == null) return;

            TxtNom.Text = _employeSelectionne.Nom;
            TxtPrenom.Text = _employeSelectionne.Prenom;
            TxtIdentifiant.Text = _employeSelectionne.Identifiant;
            TxtMotDePasse.Password = "";

            // Sélectionner le rôle
            for (int i = 0; i < CmbRole.Items.Count; i++)
            {
                if (((ComboBoxItem)CmbRole.Items[i]).Content?.ToString() == _employeSelectionne.Role)
                {
                    CmbRole.SelectedIndex = i;
                    break;
                }
            }

            // Mettre à jour le texte du bouton Suspendre
            // TÂCHE 6 : cycle Actif → Suspendre / Indisponible → Actif (Réactiver)
            BtnSuspendre.Content = _employeSelectionne.Statut switch
            {
                "Actif"        => "Suspendre",
                "Indisponible" => "Réactiver",
                _              => "Réactiver"
            };

            // Bouton Indisponible : visible seulement pour les Actifs
            if (FindName("BtnIndisponible") is System.Windows.Controls.Button btnIndisp)
                btnIndisp.Visibility = _employeSelectionne.Statut == "Actif"
                    ? System.Windows.Visibility.Visible
                    : System.Windows.Visibility.Collapsed;
        }

        // ------------------------------------------------------------------
        // Enregistrer un nouvel employé
        // ------------------------------------------------------------------
        private void BtnEnregistrer_Click(object sender, RoutedEventArgs e)
        {
            // ✅ Protection contre double-clic
            if (_enCoursEnregistrement)
            {
                AfficherMessage("Enregistrement en cours, veuillez patienter...", succes: false);
                return;
            }
            
            _enCoursEnregistrement = true;
            BtnEnregistrer.IsEnabled = false;
            
            try
            {
                if (string.IsNullOrWhiteSpace(TxtNom.Text) ||
                    string.IsNullOrWhiteSpace(TxtPrenom.Text) ||
                    string.IsNullOrWhiteSpace(TxtIdentifiant.Text) ||
                    string.IsNullOrWhiteSpace(TxtMotDePasse.Password))
                {
                    AfficherMessage("Tous les champs sont requis.", succes: false);
                    return;
                }

                // ✅ Validation de sécurité pour le nom
                if (!ValidationHelper.EstTexteSecurise(TxtNom.Text.Trim(), out string erreurNom))
                {
                    AfficherMessage($"Nom invalide : {erreurNom}", succes: false);
                    return;
                }

                // ✅ Validation de sécurité pour le prénom
                if (!ValidationHelper.EstTexteSecurise(TxtPrenom.Text.Trim(), out string erreurPrenom))
                {
                    AfficherMessage($"Prénom invalide : {erreurPrenom}", succes: false);
                    return;
                }

                // ✅ Validation de sécurité pour l'identifiant
                if (!ValidationHelper.EstTexteSecurise(TxtIdentifiant.Text.Trim(), out string erreurIdentifiant))
                {
                    AfficherMessage($"Identifiant invalide : {erreurIdentifiant}", succes: false);
                    return;
                }

                // Phase 1 : longueur minimale portée à 10 caractères (DEC-03),
                // vérification via AuthService.ValiderForceMotDePasse (liste noire incluse).
                try
                {
                    GestionCoutureApp.Services.AuthService.ValiderForceMotDePasse(TxtMotDePasse.Password);
                }
                catch (System.InvalidOperationException ex)
                {
                    AfficherMessage(ex.Message, succes: false);
                    return;
                }

                // Verifier si l'identifiant existe deja
                if (_context.Employes.Any(emp => emp.Identifiant == TxtIdentifiant.Text.Trim()))
                {
                    AfficherMessage("Cet identifiant existe déjà.", succes: false);
                    return;
                }

                // ── Avertissement doublon Nom+Prénom (non bloquant) ──────────
                // Deux employés distincts peuvent avoir le même nom (homonymes).
                // On avertit l'opérateur sans l'empêcher de continuer, pour
                // éviter la confusion entre deux fiches sans être autoritaire.
                string nomTxt    = TxtNom.Text.Trim();
                string prenomTxt = TxtPrenom.Text.Trim();
                bool doublonNomPrenom = _context.Employes.Any(emp =>
                    emp.Nom == nomTxt && emp.Prenom == prenomTxt);

                if (doublonNomPrenom)
                {
                    var confirm = MessageBox.Show(
                        $"Attention : un employé nommé « {prenomTxt} {nomTxt} » existe déjà.\n\n" +
                        "S'il s'agit d'une personne différente (homonyme), " +
                        "assurez-vous d'utiliser un identifiant de connexion distinct.\n\n" +
                        "Voulez-vous continuer la création ?",
                        "Doublon de nom possible",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (confirm != MessageBoxResult.Yes) return;
                }

                if (CmbRole.SelectedIndex < 0)
                {
                    AfficherMessage("Sélectionnez un rôle.", succes: false);
                    return;
                }

                var employe = new Employe
                {
                    Nom = TxtNom.Text.Trim(),
                    Prenom = TxtPrenom.Text.Trim(),
                    Identifiant = TxtIdentifiant.Text.Trim(),
                    MotDePasse = HashMotDePasse(TxtMotDePasse.Password),
                    Role = ((ComboBoxItem)CmbRole.SelectedItem).Content?.ToString() ?? "",
                    Statut = "Actif"
                };

                _context.Employes.Add(employe);
                _context.SaveChanges();

                AfficherMessage("Employé ajouté avec succès.", succes: true);
                ChargerEmployes();
                ViderFormulaire();
            }
            catch (DbUpdateException ex)
            {
                // Filet de securite : meme si la verification applicative ci-dessus
                // n'a rien trouve (course rare), l'index unique en base (voir
                // ApplicationDbContext) refusera un identifiant en double.
                AfficherMessage("Impossible d'enregistrer : " + (ex.InnerException?.Message ?? ex.Message), succes: false);
            }
            finally
            {
                // ✅ Toujours réactiver le bouton
                _enCoursEnregistrement = false;
                BtnEnregistrer.IsEnabled = true;
            }
        }

        private void TxtMotDePasse_PasswordChanged(object sender, RoutedEventArgs e)
        {
            string motDePasse = TxtMotDePasse.Password;
            if (string.IsNullOrEmpty(motDePasse))
            {
                TxtMotDePasseAide.Text =
                    $"Minimum {AuthService.LongueurMinimaleMotDePasse} caractères, avec au moins une lettre et un chiffre.";
                TxtMotDePasseAide.Foreground = System.Windows.Media.Brushes.Gray;
                return;
            }

            string? erreur = AuthService.ObtenirErreurForceMotDePasse(motDePasse);
            if (erreur == null)
            {
                TxtMotDePasseAide.Text = "Mot de passe conforme aux exigences.";
                TxtMotDePasseAide.Foreground = System.Windows.Media.Brushes.SeaGreen;
            }
            else
            {
                TxtMotDePasseAide.Text = erreur;
                TxtMotDePasseAide.Foreground = System.Windows.Media.Brushes.Firebrick;
            }
        }

        // ------------------------------------------------------------------
        // Modifier un employé
        // ------------------------------------------------------------------
        private void BtnModifier_Click(object sender, RoutedEventArgs e)
        {
            // ✅ Protection contre double-clic
            if (_enCoursModification)
            {
                AfficherMessage("Modification en cours, veuillez patienter...", succes: false);
                return;
            }
            
            _enCoursModification = true;
            BtnModifier.IsEnabled = false;
            
            try
            {
                if (_employeSelectionne == null)
                {
                    AfficherMessage("Sélectionnez un employé à modifier.", succes: false);
                    return;
                }

                if (CmbRole.SelectedIndex < 0)
                {
                    AfficherMessage("Sélectionnez un rôle.", succes: false);
                    return;
                }

                if (string.IsNullOrWhiteSpace(TxtNom.Text) ||
                    string.IsNullOrWhiteSpace(TxtPrenom.Text) ||
                    string.IsNullOrWhiteSpace(TxtIdentifiant.Text))
                {
                    AfficherMessage("Le nom, le prénom et l'identifiant sont requis.", succes: false);
                    return;
                }

                // Un autre employe (different de celui en cours de modification)
                // ne doit pas deja utiliser cet identifiant.
                if (_context.Employes.Any(emp => emp.Identifiant == TxtIdentifiant.Text.Trim()
                                               && emp.IdEmploye != _employeSelectionne.IdEmploye))
                {
                    AfficherMessage("Cet identifiant est déjà utilisé par un autre employé.", succes: false);
                    return;
                }

                // CORRECTIF (incohérence métier / risque de verrouillage) : rien
                // n'empêchait de changer le rôle du dernier compte "Boss" actif
                // vers un autre rôle (Secrétaire/Couturier). Résultat possible :
                // plus aucun compte "Boss" actif dans toute l'application, donc
                // plus personne ne peut accéder à la gestion des employés, des
                // types de vêtements ou des commissions — un verrouillage complet
                // dont on ne peut se sortir qu'en modifiant la base à la main.
                string nouveauRole = ((ComboBoxItem)CmbRole.SelectedItem).Content?.ToString() ?? "";
                if (_employeSelectionne.Role == "Boss" && nouveauRole != "Boss")
                {
                    int nbAutresBossActifs = _context.Employes.Count(emp =>
                        emp.Role == "Boss" && emp.Statut == "Actif" && emp.IdEmploye != _employeSelectionne.IdEmploye);

                    if (nbAutresBossActifs == 0)
                    {
                        AfficherMessage(
                            "Impossible de changer ce rôle : c'est le dernier compte Boss actif. " +
                            "Créez ou réactivez un autre compte Boss avant de modifier celui-ci.",
                            succes: false);
                        return;
                    }
                }

                // ✅ Validation de sécurité pour le nom
                if (!ValidationHelper.EstTexteSecurise(TxtNom.Text.Trim(), out string erreurNom))
                {
                    AfficherMessage($"Nom invalide : {erreurNom}", succes: false);
                    return;
                }

                // ✅ Validation de sécurité pour le prénom
                if (!ValidationHelper.EstTexteSecurise(TxtPrenom.Text.Trim(), out string erreurPrenom))
                {
                    AfficherMessage($"Prénom invalide : {erreurPrenom}", succes: false);
                    return;
                }

                // ✅ Validation de sécurité pour l'identifiant
                if (!ValidationHelper.EstTexteSecurise(TxtIdentifiant.Text.Trim(), out string erreurIdentifiant))
                {
                    AfficherMessage($"Identifiant invalide : {erreurIdentifiant}", succes: false);
                    return;
                }

                _employeSelectionne.Nom = TxtNom.Text.Trim();
                _employeSelectionne.Prenom = TxtPrenom.Text.Trim();
                _employeSelectionne.Identifiant = TxtIdentifiant.Text.Trim();
                _employeSelectionne.Role = nouveauRole;

                // Mettre a jour le mot de passe seulement si saisi
                if (!string.IsNullOrWhiteSpace(TxtMotDePasse.Password))
                {
                    // Phase 1 : validation via AuthService.ValiderForceMotDePasse (10 car., liste noire).
                    try
                    {
                        GestionCoutureApp.Services.AuthService.ValiderForceMotDePasse(TxtMotDePasse.Password);
                    }
                    catch (System.InvalidOperationException ex)
                    {
                        AfficherMessage(ex.Message, succes: false);
                        return;
                    }
                    _employeSelectionne.MotDePasse = HashMotDePasse(TxtMotDePasse.Password);
                }

                _context.SaveChanges();
                
                AfficherMessage("Employé modifié avec succès.", succes: true);
                ChargerEmployes();
                // On ne vide PAS le formulaire après modification : l'utilisateur
                // voit le message de succès et peut continuer à modifier si besoin.
            }
            catch (DbUpdateException ex)
            {
                AfficherMessage("Impossible d'enregistrer : " + (ex.InnerException?.Message ?? ex.Message), succes: false);
            }
            finally
            {
                // ✅ Toujours réactiver le bouton
                _enCoursModification = false;
                BtnModifier.IsEnabled = true;
            }
        }

        // ------------------------------------------------------------------
        // Suspendre ou Réactiver un employé
        // ------------------------------------------------------------------
        private void BtnSuspendre_Click(object sender, RoutedEventArgs e)
        {
            if (_employeSelectionne == null)
            {
                AfficherMessage("Sélectionnez un employé.", succes: false);
                return;
            }

            // Ne pas suspendre le Boss
            if (_employeSelectionne.Role == "Boss")
            {
                AfficherMessage("Impossible de suspendre le Boss.", succes: false);
                return;
            }

            string nomComplet = _employeSelectionne.Prenom + " " + _employeSelectionne.Nom;

            if (_employeSelectionne.Statut == "Actif")
            {
                // TÂCHE 6 : cycle Actif → Indisponible → Suspendu → Actif
                // Le Boss choisit l'action via le libellé du bouton
                _employeSelectionne.Statut = "Suspendu";
                _context.SaveChanges();
                AfficherMessage(nomComplet + " suspendu.", succes: true);
            }
            else if (_employeSelectionne.Statut == "Indisponible")
            {
                _employeSelectionne.Statut = "Actif";
                _context.SaveChanges();
                AfficherMessage(nomComplet + " remis actif.", succes: true);
            }
            else
            {
                _employeSelectionne.Statut = "Actif";
                _context.SaveChanges();
                AfficherMessage(nomComplet + " réactivé.", succes: true);
            }

            ChargerEmployes();
            ViderFormulaire();
        }

        // ------------------------------------------------------------------
        // Vider le formulaire
        // ------------------------------------------------------------------
        private void BtnVider_Click(object sender, RoutedEventArgs e)
        {
            ViderFormulaire();
        }

        private void ViderFormulaire()
        {
            _employeSelectionne = null;
            TxtNom.Clear();
            TxtPrenom.Clear();
            TxtIdentifiant.Clear();
            TxtMotDePasse.Clear();
            CmbRole.SelectedIndex = -1;
            BtnSuspendre.Content = "Suspendre";
            GridEmployes.SelectedItem = null;
            // Efface le message de retour quand on vide le formulaire
            BorderMessage.Visibility = System.Windows.Visibility.Collapsed;
            TxtMessage.Text = string.Empty;
        }

        // ------------------------------------------------------------------
        // Affichage du message de retour — CORRECTIF DU BUG :
        // avant, seul le chemin de succes rendait BorderMessage visible ;
        // toutes les erreurs de validation restaient invisibles a l'ecran.
        // Desormais un seul point de sortie rend TOUJOURS le message visible,
        // qu'il s'agisse d'un succes ou d'une erreur.
        // ------------------------------------------------------------------
        private void AfficherMessage(string texte, bool succes)
        {
            TxtMessage.Text = texte;
            TxtMessage.Foreground = succes
                ? System.Windows.Media.Brushes.Green
                : System.Windows.Media.Brushes.Red;

            BorderMessage.Background = new System.Windows.Media.SolidColorBrush(
                succes
                    ? System.Windows.Media.Color.FromRgb(236, 253, 245)   // vert clair
                    : System.Windows.Media.Color.FromRgb(254, 242, 242)); // rouge clair

            BorderMessage.Visibility = System.Windows.Visibility.Visible;
        }

        // ------------------------------------------------------------------
        // Hachage sécurisé (PBKDF2 + sel) — logique centralisée dans Helpers/PasswordHasher.cs
        // ------------------------------------------------------------------
        private static string HashMotDePasse(string motDePasse)
            => GestionCoutureApp.Helpers.PasswordHasher.Hasher(motDePasse);

        // ✅ Validation sécurisée pour le nom de l'employé
        private void TxtNom_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            try
            {
                ValidationHelper.TextBox_PreviewTextInputTexteSecurise(sender, e);
            }
            catch
            {
                e.Handled = true;
            }
        }

        // ✅ Validation sécurisée pour le prénom de l'employé
        private void TxtPrenom_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            try
            {
                ValidationHelper.TextBox_PreviewTextInputTexteSecurise(sender, e);
            }
            catch
            {
                e.Handled = true;
            }
        }

        // ✅ Validation sécurisée pour l'identifiant de l'employé
        private void TxtIdentifiant_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            try
            {
                ValidationHelper.TextBox_PreviewTextInputTexteSecurise(sender, e);
            }
            catch
            {
                e.Handled = true;
            }
        }
    }
}
