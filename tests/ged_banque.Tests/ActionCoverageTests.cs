using System.Reflection;
using ged_banque.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 1.1: every public action of <see cref="DocumentsController"/> and its subclasses either takes no
/// identifier of a document (and is listed as such), or is covered by an HTTP test per role (named below, and
/// checked to exist). A new action, or a new Guid input on an existing one, fails the build until it is classified.
/// </summary>
public sealed class ActionCoverageTests
{
    // Actions whose inputs hold no identifier at all (pages, templates, import wizards driven by file names).
    private static readonly HashSet<string> NoIdentifierInput =
    [
        "MesDemandes", "Importer", "TelechargerModeleImport", "AnalyserImport",
        "AnalyserImportDossier", "ConfirmerImportDossier",
        // Only a page number: the scope (direction, managed types, space) comes from the access policy, tested by role in
        // PublicationAnnouncementTests.The_history_lists_what_each_subject_manages_and_keeps_the_addresses_and_the_message.
        "HistoriqueMails"
    ];

    // Actions with an identifier (document, version, request, direction, category...) -> the test that exercises them by role.
    private static readonly Dictionary<string, string[]> Covered = new()
    {
        // The import id is a server-issued Guid (never a path): the test forges ids and path-like values and checks nothing is imported.
        ["ConfirmerImport"] = [nameof(ImportSourceIdTests) + "." + nameof(ImportSourceIdTests.The_confirmation_form_carries_an_id_and_only_a_file_saved_by_the_application_can_be_imported)],
        ["Index"] = [nameof(ReadAccessHttpTests) + "." + nameof(ReadAccessHttpTests.The_list_and_the_export_contain_exactly_the_visible_documents)],
        ["Archives"] = [nameof(ReadAccessHttpTests) + "." + nameof(ReadAccessHttpTests.The_list_and_the_export_contain_exactly_the_visible_documents)],
        ["ExporterExcel"] = [nameof(ReadAccessHttpTests) + "." + nameof(ReadAccessHttpTests.The_list_and_the_export_contain_exactly_the_visible_documents)],
        ["Details"] = [nameof(ReadAccessHttpTests) + "." + nameof(ReadAccessHttpTests.Details_follows_the_rules_table_for_every_profile_and_document)],
        ["Telecharger"] = [nameof(ReadAccessHttpTests) + "." + nameof(ReadAccessHttpTests.Download_and_preview_follow_the_rules_table_for_every_profile_and_document)],
        ["Previsualiser"] = [nameof(ReadAccessHttpTests) + "." + nameof(ReadAccessHttpTests.Download_and_preview_follow_the_rules_table_for_every_profile_and_document)],
        ["PrevisualiserFlux"] = [nameof(ReadAccessHttpTests) + "." + nameof(ReadAccessHttpTests.Download_and_preview_follow_the_rules_table_for_every_profile_and_document)],
        ["TelechargerCopieDemande"] = [nameof(ArchiveCopyAccessTests) + "." + nameof(ArchiveCopyAccessTests.The_copy_is_served_to_its_requester_only_and_only_while_every_condition_holds)],
        ["ConsulterCopieDemande"] = [nameof(ArchiveCopyAccessTests) + "." + nameof(ArchiveCopyAccessTests.The_copy_is_served_to_its_requester_only_and_only_while_every_condition_holds)],
        ["DemandeAcces"] =
        [
            nameof(AccessRequestRulesTests) + "." + nameof(AccessRequestRulesTests.A_second_request_for_the_same_document_while_one_is_pending_creates_nothing),
            nameof(ArchiveCopyAccessTests) + "." + nameof(ArchiveCopyAccessTests.Q7_an_editor_of_another_direction_files_a_request_and_gets_the_copy_only_until_it_expires)
        ],
        ["Create"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.An_editor_chooses_the_direction_of_the_document_they_publish)],
        ["PublierNouvelleVersion"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.A_new_version_is_accepted_only_for_documents_the_subject_may_edit)],
        ["Annoncer"] = [nameof(PublicationAnnouncementTests) + "." + nameof(PublicationAnnouncementTests.Only_a_subject_who_may_edit_the_document_announces_it_and_an_archived_one_cannot_be_announced)],
        ["Bloquer"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.Block_and_unblock_are_for_administrators_only_whatever_the_direction)],
        ["Debloquer"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.Block_and_unblock_are_for_administrators_only_whatever_the_direction)],
        ["Archiver"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.Archive_and_reactivate_change_only_the_documents_the_subject_may_edit)],
        ["Desarchiver"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.Archive_and_reactivate_change_only_the_documents_the_subject_may_edit)],
        ["ConfirmerArchivageMasse"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.Mass_archive_ignores_documents_the_subject_may_not_change)],
        ["ExecuterArchivageMasse"] = [nameof(WriteAccessHttpTests) + "." + nameof(WriteAccessHttpTests.Mass_archive_ignores_documents_the_subject_may_not_change)]
    };

    private static readonly Type[] Controllers = [typeof(DocumentsController), typeof(EspaceController)];

    private static List<MethodInfo> Actions() =>
        Controllers.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<NonActionAttribute>() == null && !m.IsSpecialName)
            .Where(m => m.GetBaseDefinition().DeclaringType == m.DeclaringType)   // declared here, not an override of Controller
            .Where(m => typeof(Task<IActionResult>).IsAssignableFrom(m.ReturnType) || typeof(IActionResult).IsAssignableFrom(m.ReturnType))
            .ToList();

    private static bool IsIdentifier(Type type) =>
        type == typeof(Guid) || type == typeof(Guid?)
        || (type.IsGenericType && type.GetGenericArguments().Any(a => a == typeof(Guid) || a == typeof(Guid?)));

    private static bool IsBinding(Type type) =>
        type.IsClass && type != typeof(string) && !type.Namespace!.StartsWith("Microsoft")
        && !type.IsInterface && type.Namespace!.StartsWith("ged_banque.ViewModels");

    /// <summary>True when a parameter, or a property of a bound view model, is a Guid or a collection of Guids.</summary>
    internal static bool HasIdentifierInput(MethodInfo action) =>
        action.GetParameters().Any(p =>
            IsIdentifier(p.ParameterType)
            || (IsBinding(p.ParameterType)
                && p.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(pr => IsIdentifier(pr.PropertyType))));

    [Fact]
    public void Every_public_action_is_classified()
    {
        var names = Actions().Select(a => a.Name).Distinct().Order().ToList();
        var unclassified = names.Where(n => !NoIdentifierInput.Contains(n) && !Covered.ContainsKey(n)).ToList();

        Assert.True(unclassified.Count == 0,
            "Classify these actions in ActionCoverageTests (no identifier input, or an HTTP test per role): " + string.Join(", ", unclassified));
        Assert.NotEmpty(names);
    }

    [Fact]
    public void An_action_with_an_identifier_input_is_never_listed_as_having_none()
    {
        var wrong = Actions().Where(HasIdentifierInput).Select(a => a.Name).Distinct()
            .Where(NoIdentifierInput.Contains).ToList();

        Assert.True(wrong.Count == 0,
            "These actions take a Guid (parameter or view-model property): they need a covering test, not the 'no identifier' list: " + string.Join(", ", wrong));
    }

    [Fact]
    public void Every_covering_test_named_here_exists_and_every_listed_action_exists()
    {
        var actionNames = Actions().Select(a => a.Name).ToHashSet();
        var stale = NoIdentifierInput.Concat(Covered.Keys).Where(n => !actionNames.Contains(n)).ToList();
        Assert.True(stale.Count == 0, "Not actions any more: " + string.Join(", ", stale));

        var testMethods = typeof(ActionCoverageTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<FactAttribute>().Any())
                .Select(m => t.Name + "." + m.Name))
            .ToHashSet();

        var missing = Covered.SelectMany(kv => kv.Value.Select(test => (Action: kv.Key, Test: test)))
            .Where(x => !testMethods.Contains(x.Test)).ToList();
        Assert.True(missing.Count == 0, "Covering tests that do not exist: " + string.Join(", ", missing.Select(x => $"{x.Action} -> {x.Test}")));
    }

    [Fact]
    public void The_identifier_detector_sees_guids_in_parameters_and_in_view_models()
    {
        var details = Actions().First(a => a.Name == "Details");                          // Guid id
        var archiving = Actions().First(a => a.Name == "ConfirmerArchivageMasse");        // List<Guid>
        var create = Actions().First(a => a.Name == "Create" && a.GetParameters().Length == 1); // Guid properties of a view model
        var listPage = Actions().First(a => a.Name == "MesDemandes");                     // nothing

        Assert.True(HasIdentifierInput(details));
        Assert.True(HasIdentifierInput(archiving));
        Assert.True(HasIdentifierInput(create));
        Assert.False(HasIdentifierInput(listPage));
    }
}
