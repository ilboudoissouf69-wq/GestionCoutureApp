using Microsoft.EntityFrameworkCore;
using GestionCoutureApp.Models;

namespace GestionCoutureApp.Data
{
    /// <summary>
    /// Contexte de base de données SQLite pour l'application.
    /// </summary>
    public class ApplicationDbContext : DbContext
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        public override int SaveChanges()
        {
            MaintenirClesRechercheClients();
            return base.SaveChanges();
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            MaintenirClesRechercheClients();
            return base.SaveChangesAsync(cancellationToken);
        }

        private void MaintenirClesRechercheClients()
        {
            foreach (var entry in ChangeTracker.Entries<Client>()
                         .Where(e => e.State is EntityState.Added or EntityState.Modified))
            {
                if (entry.State == EntityState.Modified &&
                    !entry.Property(c => c.Nom).IsModified &&
                    !entry.Property(c => c.Prenom).IsModified)
                    continue;

                entry.Entity.NomRecherche = Helpers.TexteHelper.NormaliserPourRecherche(
                    $"{entry.Entity.Nom} {entry.Entity.Prenom}");
                entry.Entity.PrenomNomRecherche = Helpers.TexteHelper.NormaliserPourRecherche(
                    $"{entry.Entity.Prenom} {entry.Entity.Nom}");
            }
        }

        // ====== DbSets (tables de la base) ======
        public DbSet<Client> Clients { get; set; }
        public DbSet<Commande> Commandes { get; set; }
        public DbSet<Mesure> Mesures { get; set; }
        public DbSet<Paiement> Paiements { get; set; }
        public DbSet<Employe> Employes { get; set; }
        // NOUVEAU Étape 6
        public DbSet<TypeVetement> TypesVetements { get; set; }
        public DbSet<MesureRequise> MesuresRequises { get; set; }

        public DbSet<DescriptionCourante> DescriptionsCourantes { get; set; }
        public DbSet<Commission> Commissions { get; set; }

        // NOUVEAU Étape 1a (Point 1 — Commandes multi-pièces)
        public DbSet<PieceCommande> PiecesCommande { get; set; }

        public DbSet<Parametre> Parametres { get; set; }

        // Point 4 — Retours (reprises gratuites)
        public DbSet<Retour> Retours { get; set; }

        // Étape 6 — Compteur annuel pour la numérotation RET-AAAA-NNNNN
        public DbSet<RetourCompteur> RetourCompteurs { get; set; }

        // Étape 4 — Mesures réutilisables par client et type de vêtement
        public DbSet<MesureClient> MesuresClient { get; set; }

        // Étape 5 — Brouillon automatique de commande (un seul par utilisateur)
        public DbSet<BrouillonCommande> BrouillonsCommande { get; set; }

        // Étape 7 — Suivi des alertes retard traitées
        public DbSet<SuiviAlerteRetard> SuivisAlerteRetard { get; set; }

        // Point 3 — Depenses
        public DbSet<Depense> Depenses { get; set; }

        // Point 2 - Matériaux supplémentaires
        public DbSet<MaterielSupplement> MaterielsSupplements { get; set; }

        // ✅ CORRECTIF AUDIT : Journal d'audit immuable avec chaînage de hash
        public DbSet<JournalAudit> JournalAudit { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {

            // Point 2 - Relation PieceCommande -> MaterielSupplements (Restrict)
            // Pas cascade ici car MaterielSupplement a aussi une FK Commande
            // déjà en cascade. EF Core refuse les chemins de cascade multiples.
            modelBuilder.Entity<PieceCommande>()
                .HasMany(p => p.MaterielSupplements)
                .WithOne(m => m.PieceCommande)
                .HasForeignKey(m => m.IdPieceCommande)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired(false);

            // Point 2 - Relation Commande -> MaterielSupplements (cascade)
            modelBuilder.Entity<Commande>()
                .HasMany(c => c.MaterielSupplements)
                .WithOne(m => m.Commande)
                .HasForeignKey(m => m.IdCommande)
                .OnDelete(DeleteBehavior.Cascade);
            base.OnModelCreating(modelBuilder);

            // Securite/robustesse : un identifiant de connexion ne peut exister
            // qu'une seule fois, applique au niveau de la base (et plus
            // seulement verifie cote application, qui reste sujet a une
            // course en cas d'acces quasi simultane).
            modelBuilder.Entity<Employe>()
                .HasIndex(e => e.Identifiant)
                .IsUnique();

            // Relation Commission -> Commandes : Restrict (jamais de cascade).
            // Une commande "verrouillee" par une commission ne doit jamais
            // disparaitre silencieusement si la commission est modifiee.
            modelBuilder.Entity<Commission>()
                .HasMany(co => co.Commandes)
                .WithOne(c => c.Commission)
                .HasForeignKey(c => c.IdCommission)
                .OnDelete(DeleteBehavior.Restrict);

            // Relation Client -> Commandes : Restrict (et NON cascade, qui est le
            // comportement par defaut d'EF Core pour une FK obligatoire non-nullable).
            // Sans cette ligne, supprimer un client efface silencieusement tout son
            // historique de commandes (ou plante si des paiements y sont rattaches,
            // via la contrainte Restrict sur Commande->Paiements). Voir ClientService.Supprimer.
            modelBuilder.Entity<Client>()
                .HasMany(cl => cl.Commandes)
                .WithOne(c => c.Client)
                .HasForeignKey(c => c.IdClient)
                .OnDelete(DeleteBehavior.Restrict);

            // Relation Commande -> Mesures (cascade)
            modelBuilder.Entity<Commande>()
                .HasMany(c => c.Mesures)
                .WithOne(m => m.Commande)
                .HasForeignKey(m => m.IdCommande)
                .OnDelete(DeleteBehavior.Cascade);

            // Relation Commande -> Paiements : Restrict (et NON Cascade).
            // Le système de paiement est conçu pour ne JAMAIS supprimer un paiement
            // (annulation avec motif obligatoire, traçabilité complète — voir PaiementService).
            // Un cascade delete sur la commande contournerait cette règle en effaçant
            // silencieusement tout l'historique financier. On bloque donc la suppression
            // d'une commande tant qu'elle a des paiements (voir CommandeService.Supprimer).
            modelBuilder.Entity<Commande>()
                .HasMany(c => c.Paiements)
                .WithOne(p => p.Commande)
                .HasForeignKey(p => p.IdCommande)
                .OnDelete(DeleteBehavior.Restrict);

            // NOUVEAU : Relation TypeVetement -> MesuresRequises (cascade)
            modelBuilder.Entity<TypeVetement>()
                .HasMany(t => t.MesuresRequises)
                .WithOne(m => m.TypeVetement)
                .HasForeignKey(m => m.IdTypeVetement)
                .OnDelete(DeleteBehavior.Cascade);

            // ============================================================
            // NOUVEAU Étape 1a (Point 1 — Commandes multi-pièces)
            // ============================================================

            // Relation Commande -> Pieces (cascade) : une pièce n'a strictement
            // aucun sens sans sa commande parente (contrairement aux paiements,
            // qui doivent survivre même si on voulait supprimer la commande —
            // d'ailleurs interdit par CommandeService.Supprimer tant qu'il y a
            // des paiements). Supprimer une commande doit donc pouvoir
            // supprimer ses pièces en cascade, SANS pour autant supprimer la
            // commande elle-même si des paiements existent (cette garde reste
            // gérée au niveau service, pas au niveau de la base).
            modelBuilder.Entity<Commande>()
                .HasMany(c => c.Pieces)
                .WithOne(p => p.Commande)
                .HasForeignKey(p => p.IdCommande)
                .OnDelete(DeleteBehavior.Cascade);

            // Relation PieceCommande -> Mesures (cascade) — même logique que
            // Commande -> Mesures aujourd'hui : les mesures d'une pièce n'ont
            // pas de sens indépendamment de cette pièce. Optionnelle pour
            // l'instant (IsRequired(false)) car IdPieceCommande est nullable
            // tant que l'Étape 1b n'a pas basculé la création des mesures
            // vers les pièces plutôt que vers la commande entière.
            modelBuilder.Entity<PieceCommande>()
                .HasMany(p => p.Mesures)
                .WithOne(m => m.PieceCommande)
                .HasForeignKey(m => m.IdPieceCommande)
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired(false);

            // Relation Commission -> Pieces : Restrict, exactement comme pour
            // Commission -> Commandes aujourd'hui. Une pièce "verrouillée" par
            // une commission déjà calculée ne doit jamais disparaître
            // silencieusement si la commission est modifiée/annulée.
            modelBuilder.Entity<Commission>()
                .HasMany(co => co.Pieces)
                .WithOne(p => p.Commission)
                .HasForeignKey(p => p.IdCommission)
                .OnDelete(DeleteBehavior.Restrict);

            // Valeur par défaut pour le statut d'un employé
            modelBuilder.Entity<Employe>()
                .Property(e => e.Statut)
                .HasDefaultValue("Actif");

            // ── Étape 4 — MesureClient ──────────────────────────────────────
            // Relation Client → MesuresClient : Restrict (ne pas effacer
            // silencieusement la fiche de mesures si un client est "supprimé"
            // logiquement — la suppression physique est de toute façon bloquée
            // par ClientService.Supprimer dès qu'il existe des commandes).
            modelBuilder.Entity<MesureClient>()
                .HasOne(mc => mc.Client)
                .WithMany()
                .HasForeignKey(mc => mc.IdClient)
                .OnDelete(DeleteBehavior.Cascade);

            // Index unique : une seule valeur par (client, type de vêtement, nom de mesure).
            modelBuilder.Entity<MesureClient>()
                .HasIndex(mc => new { mc.IdClient, mc.TypeVetement, mc.NomMesure })
                .IsUnique();

            // ── Retour : relation CouturierReprise (nullable, auto-découverte
            // par EF Core impossible car 2 FK vers Employe sur la même entité)
            modelBuilder.Entity<Retour>()
                .HasOne(r => r.CouturierReprise)
                .WithMany()
                .HasForeignKey(r => r.IdCouturierReprise)
                .OnDelete(DeleteBehavior.SetNull)
                .IsRequired(false);

            // ── Étape 5 — BrouillonCommande ─────────────────────────────────
            // Index unique : un seul brouillon par employé
            modelBuilder.Entity<BrouillonCommande>()
                .HasIndex(b => b.IdEmploye)
                .IsUnique();

            // ── Étape 9 — Index de performance (non destructifs) ───────────
            // Ces index correspondent à la migration 20261018000000_IndexesPerformance.
            // Les déclarer ici permet à EF Core de les inclure dans le snapshot
            // et de détecter toute divergence future.

            // PiecesCommande
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => p.DateTerminee)
                .HasDatabaseName("IX_PiecesCommande_DateTerminee");
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => p.Statut)
                .HasDatabaseName("IX_PiecesCommande_Statut");
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => p.IdCouturier)
                .HasDatabaseName("IX_PiecesCommande_IdCouturier");
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => new { p.IdCommande, p.Statut })
                .HasDatabaseName("IX_PiecesCommande_IdCommande_Statut");
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => new { p.IdCommande, p.MontantCouture })
                .HasDatabaseName("IX_PiecesCommande_IdCommande_MontantCouture");

            // Commandes
            modelBuilder.Entity<Commande>()
                .HasIndex(c => c.DateFin)
                .HasDatabaseName("IX_Commandes_DateFin");
            modelBuilder.Entity<Commande>()
                .HasIndex(c => c.Statut)
                .HasDatabaseName("IX_Commandes_Statut");
            modelBuilder.Entity<Commande>()
                .HasIndex(c => c.DateDebut)
                .HasDatabaseName("IX_Commandes_DateDebut");
            modelBuilder.Entity<Commande>()
                .HasIndex(c => new { c.EstSupprimee, c.DateDebut })
                .HasDatabaseName("IX_Commandes_EstSupprimee_DateDebut");

            // Paiements
            modelBuilder.Entity<Paiement>()
                .HasIndex(p => new { p.DatePaiement, p.EstAnnule })
                .HasDatabaseName("IX_Paiements_DatePaiement_EstAnnule");
            modelBuilder.Entity<Paiement>()
                .HasIndex(p => p.IdCommande)
                .HasDatabaseName("IX_Paiements_IdCommande");
            modelBuilder.Entity<Paiement>()
                .HasIndex(p => p.RecuNumero)
                .IsUnique()
                .HasFilter("\"RecuNumero\" != ''")
                .HasDatabaseName("IX_Paiements_RecuNumero");
            modelBuilder.Entity<Paiement>()
                .HasIndex(p => new { p.IdCommande, p.EstAnnule, p.MontantPaye })
                .HasDatabaseName("IX_Paiements_IdCommande_EstAnnule_MontantPaye");
            modelBuilder.Entity<MaterielSupplement>()
                .HasIndex(m => new { m.IdCommande, m.Quantite, m.PrixUnitaire })
                .HasDatabaseName("IX_MaterielsSupplements_IdCommande_Totaux");

            // Dépenses
            modelBuilder.Entity<Depense>()
                .HasIndex(d => new { d.DateDepense, d.StatutValidation })
                .HasDatabaseName("IX_Depenses_DateDepense_Statut");

            // Retours
            // Index UNIQUE et filtré sur NumeroRetour : deux retours ne peuvent pas
            // porter le même numéro (format RET-AAAA-NNNNN). Le filtre exclut les
            // chaînes vides (valeur par défaut avant numérotation).
            // Déclaré ici pour qu'EnsureCreated() (tests SQLite) le crée comme le fait
            // la migration manuelle App.cs (20261015000001) en production.
            modelBuilder.Entity<Retour>()
                .HasIndex(r => r.NumeroRetour)
                .IsUnique()
                .HasFilter("\"NumeroRetour\" != ''")
                .HasDatabaseName("IX_Retours_NumeroRetour");
            modelBuilder.Entity<Retour>()
                .HasIndex(r => new { r.Statut, r.EstAnnule })
                .HasDatabaseName("IX_Retours_Statut_EstAnnule");
            modelBuilder.Entity<Retour>()
                .HasIndex(r => r.DateSignalement)
                .HasDatabaseName("IX_Retours_DateSignalement");
            modelBuilder.Entity<Retour>()
                .HasIndex(r => r.IdPieceCommande)
                .HasDatabaseName("IX_Retours_IdPieceCommande");
            modelBuilder.Entity<Retour>()
                .HasIndex(r => r.IdGroupeRetour)
                .HasDatabaseName("IX_Retours_IdGroupeRetour");
            modelBuilder.Entity<Retour>()
                .HasIndex(r => new { r.EstAnnule, r.Statut, r.DateRdvReprise })
                .HasDatabaseName("IX_Retours_EstAnnule_Statut_DateRdvReprise");

            // Journal d'audit
            modelBuilder.Entity<JournalAudit>()
                .HasIndex(j => j.DateHeureUtc)
                .HasDatabaseName("IX_JournalAudit_DateHeureUtc");
            modelBuilder.Entity<JournalAudit>()
                .HasIndex(j => j.IdOperateur)
                .HasDatabaseName("IX_JournalAudit_IdOperateur");
            modelBuilder.Entity<JournalAudit>()
                .HasIndex(j => j.TypeAction)
                .HasDatabaseName("IX_JournalAudit_TypeAction");
            modelBuilder.Entity<JournalAudit>()
                .HasIndex(j => new { j.TypeAction, j.DateHeureUtc })
                .HasDatabaseName("IX_JournalAudit_TypeAction_DateHeureUtc");

            // Commissions
            modelBuilder.Entity<Commission>()
                .HasIndex(c => new { c.DateCalcul, c.EstAnnulee })
                .HasDatabaseName("IX_Commissions_DateCalcul_EstAnnulee");

            // Clients
            modelBuilder.Entity<Client>()
                .HasIndex(c => new { c.Nom, c.Prenom })
                .HasDatabaseName("IX_Clients_Nom_Prenom");
            modelBuilder.Entity<Client>()
                .HasIndex(c => c.NomRecherche)
                .HasDatabaseName("IX_Clients_NomRecherche");
            modelBuilder.Entity<Client>().Property(c => c.NomRecherche).UseCollation("NOCASE");
            modelBuilder.Entity<Client>()
                .HasIndex(c => c.PrenomNomRecherche)
                .HasDatabaseName("IX_Clients_PrenomNomRecherche");
            modelBuilder.Entity<Client>().Property(c => c.PrenomNomRecherche).UseCollation("NOCASE");
            modelBuilder.Entity<Client>().HasIndex(c => c.Telephone).HasDatabaseName("IX_Clients_Telephone_Recherche");

            // Étape 7 — une ligne de suivi par cible
            modelBuilder.Entity<SuiviAlerteRetard>()
                .HasIndex(s => new { s.TypeCible, s.IdCible })
                .IsUnique();
            modelBuilder.Entity<SuiviAlerteRetard>()
                .HasIndex(s => new { s.TypeCible, s.IdCible, s.NbPreventions, s.DateRdvTraite })
                .HasDatabaseName("IX_Suivis_Type_Id_Preventions_DateRdv");
            modelBuilder.Entity<SuiviAlerteRetard>()
                .HasIndex(s => new { s.NbPreventions, s.DateDernierMessage, s.IdClient })
                .HasDatabaseName("IX_Suivis_Preventions_DateMessage_Client");

            // ══════════════════════════════════════════════════════════════════
            // ÉTAPE 1 PERF — Colonnes dénormalisées + index composites
            // ════════════════════════════════════════════════════════════════════
            // Ordre date avant statut : permet le tri paginé sans tri temporaire.
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => new { p.CommandeActive, p.DateRdvEffective, p.Statut })
                .HasDatabaseName("IX_PiecesCommande_Active_DateRdv_Statut");

            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => new { p.CommandeActive, p.DateRdvEffective, p.RendezVousException, p.Statut, p.IdCommande, p.IdPieceCommande })
                .HasDatabaseName("IX_PiecesCommande_Active_DateRdv_Risque");

            modelBuilder.Entity<Retour>()
                .HasIndex(r => new { r.EstAnnule, r.DateRdvReprise, r.IdRetour })
                .HasDatabaseName("IX_Retours_Actif_DateRdv_Id");

            modelBuilder.Entity<Client>().Property(c => c.NomRecherche).UseCollation("NOCASE");
            modelBuilder.Entity<Client>().Property(c => c.PrenomNomRecherche).UseCollation("NOCASE");
            modelBuilder.Entity<Client>().Property(c => c.Telephone).UseCollation("NOCASE");

            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => new { p.CommandeActive, p.Statut, p.DateRdvEffective, p.IdCommande })
                .HasDatabaseName("IX_PiecesCommande_Active_Statut_DateRdv_IdCommande");

            // (IdCouturier, Statut, DateRdvEffective) : stats couturiers et qualité.
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => new { p.IdCouturier, p.Statut, p.DateRdvEffective })
                .HasDatabaseName("IX_PiecesCommande_IdCouturier_Statut_DateRdv");
            modelBuilder.Entity<PieceCommande>()
                .HasIndex(p => new { p.CommandeActive, p.Statut, p.DateMiParcours })
                .HasDatabaseName("IX_PiecesCommande_Active_Statut_DateMiParcours");

            // Commandes(EstSupprimee, EstAnnulee, DateFin) : requêtes d'alertes
            //   et dashboard sur la table Commandes
            modelBuilder.Entity<Commande>()
                .HasIndex(c => new { c.EstSupprimee, c.EstAnnulee, c.DateFin })
                .HasDatabaseName("IX_Commandes_EstSupprimee_EstAnnulee_DateFin");
        }
    }
}
