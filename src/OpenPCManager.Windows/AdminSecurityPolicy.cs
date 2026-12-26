using System.Security.AccessControl;
using System.Security.Principal;

namespace OpenPCManager.Windows;

/// <summary>
/// Pure SDDL checks proving an object (such as <c>%ProgramData%\openPCManager\pua-backup</c>)
/// is owned by SYSTEM/Administrators and cannot be modified by standard users.
/// </summary>
public static class AdminSecurityPolicy
{
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdminsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    // GENERIC_WRITE | GENERIC_ALL | DELETE | WRITE_DAC | WRITE_OWNER |
    // FILE_WRITE_DATA | FILE_APPEND_DATA | FILE_WRITE_EA | FILE_DELETE_CHILD | FILE_WRITE_ATTRIBUTES
    private const int WriteOrModifyMask = unchecked((int)0x500D0156);

    public static bool IsAdminSid(SecurityIdentifier? sid) =>
        sid is not null && (sid.Equals(SystemSid) || sid.Equals(AdminsSid));

    public static bool IsAdminOnlyWritableSddl(string? sddl, bool requireProtectedDacl = true)
    {
        if (string.IsNullOrWhiteSpace(sddl))
        {
            return false;
        }

        RawSecurityDescriptor sd;
        try
        {
            sd = new RawSecurityDescriptor(sddl);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (!IsAdminSid(sd.Owner))
        {
            return false;
        }

        if (sd.DiscretionaryAcl is null
            || (requireProtectedDacl && !sd.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected)))
        {
            return false;
        }

        foreach (var ace in sd.DiscretionaryAcl)
        {
            if (ace is CommonAce common && common.AceType == AceType.AccessAllowed)
            {
                if (!IsAdminSid(common.SecurityIdentifier) && (common.AccessMask & WriteOrModifyMask) != 0)
                {
                    return false;
                }
            }
            else if (ace is ObjectAce objAce && objAce.AceType == AceType.AccessAllowedObject)
            {
                if (!IsAdminSid(objAce.SecurityIdentifier) && (objAce.AccessMask & WriteOrModifyMask) != 0)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
