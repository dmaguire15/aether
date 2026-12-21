namespace Aether.Components.Vault;

public enum TreeItemKind { Folder, Note, File }

// Names one row of the sidebar tree. Folders and notes are numbered separately,
// so a folder and a note can share an id; the kind is part of the name to tell
// them apart. Files have GUIDs instead of numbers: for a file, FileId is its id
// and Id is 0.
//
// It is a record struct, so two TreeItems with the same kind and ids are equal.
// That is what lets the Sidebar ask "is this the row whose menu is open?", and
// lets Blazor use a TreeItem as a row's @key.
public readonly record struct TreeItem(TreeItemKind Kind, int Id, Guid FileId = default)
{
    public static TreeItem ForFolder(int id) => new(TreeItemKind.Folder, id);
    public static TreeItem ForNote(int id) => new(TreeItemKind.Note, id);
    public static TreeItem ForFile(Guid id) => new(TreeItemKind.File, 0, id);
}
