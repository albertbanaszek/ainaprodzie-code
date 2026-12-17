namespace Retrofit.Auth;

/// The UI language vocabulary. The members are lowercase on purpose: they are the values stored in `app_user.language`
/// (which the `app_user_language_check` constraint also spells) and the i18n locale codes the SPA uses, so no mapping
/// sits between them.
internal enum Language
{
    en,
    pl,
}
