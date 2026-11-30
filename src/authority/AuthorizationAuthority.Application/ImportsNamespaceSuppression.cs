// Phase C13 (WP-0 §3.13): the feature is named "Imports" by the approved design (backend, Authority and frontend feature names agree).
// CA1716 objects only because "Imports" is a Visual Basic keyword; no Visual Basic consumer exists, so the namespace keeps the design name.
[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Scope = "namespaceanddescendants", Target = "~N:AuthorizationAuthority.Application.Features.Imports", Justification = "Phase C13 feature name (WP-0 §3.13); no Visual Basic consumers.")]
