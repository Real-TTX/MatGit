using MatGit.Data;

namespace MatGit.Pages.Explore;

public sealed class UsersModel() : OwnerListModel(OwnerKind.User);

public sealed class OrganizationsModel() : OwnerListModel(OwnerKind.Organization);
