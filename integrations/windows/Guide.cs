namespace Utopia.Folio;

internal static class Guide
{
    internal const string Drive = """
    Utopia in Windows Explorer

    Folio lists Windows Libraries, one per knowledge base. Open a Library
    to see its documents and ontology records together. Save documents
    inside the intended knowledge base. The Folio root is a catalog.

    Double-click .utentity to open the entity in Graph.
    Double-click .utclass or .utprop to inspect its definition in Ontology.
    Edit Utopia data changes the data field on the mounted drive. Keep format,
    version and IDs intact. Copies outside the mount are snapshots. Opening a
    snapshot navigates to its current live object and never imports edits.

    Knowledge base.json edits the name. An entity record edits canonical_name
    and type_id. Use the id from the target class. Keep other fields intact.
    Class and property definitions edit the schema. The domains of a property
    specify which classes it applies to. Utopia enforces built-in constraints.
    In Knowledge bases, Entities, open an entity and edit Facts.json to correct
    one fact interval per save. Keep its precision with each timestamp.
    A correction creates a successor fact. Reload before the next change.

    For file operations, use the Knowledge bases branch on the drive.
    The following creation and move commands apply to that branch.

    A name ending in [Open] is
    visible to other Utopia users. A restricted base uses Utopia's member list.

    Ctrl+Shift+N creates something different depending on where you are.
      Knowledge bases    A restricted knowledge base
      Library            A Utopia folder source
      Classes            An ontology class
      Properties         A relationship. Inside a class, a text attribute instead

    Under Library, copy files in. The tray reports unfinished work. A completed
    Explorer copy means local staging succeeded. Wait for the tray to confirm.
    Plain UTF-8 .txt and .md files at the top of Library can become versioned
    notes. Edit them in place. Save other documents as new originals. Published
    items can only be deleted in Utopia. Use Copy, not Move, for imports.

    Press F2 on a class, custom property, entity or knowledge base to rename it.
    An entity appears under Entities and under its class. To reclassify one,
    cut that entity folder and paste it into another class's Entities folder in
    the same knowledge base. The graph keeps its ID. Facts.json shows evidence.

    Definition.utclass or Definition.utprop holds a class or property definition. Edit a writable record
    in place, keeping its ID, key and all fields. For example, change datatype
    from text to number. Use Utopia for changes to built-ins and for deletions.
    Some editors require atomic replacement. If an editor reports a save error,
    save a local copy. Do not ignore a Recovery message.

    Use the Utopia tray menu for refresh, a direct link to the web app, and
    Recovery. The drive pauses when it cannot verify your sign-in. No file
    outside a knowledge base is imported just because Folio can see it.
    """;
}
