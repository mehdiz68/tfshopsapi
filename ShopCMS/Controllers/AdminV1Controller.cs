using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Configuration;
using System.Data.Entity;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using System.Web.Mvc;
using System.Web.Security;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNet.Identity;
using Microsoft.AspNet.Identity.Owin;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using TfShop.Infrastructure.Security;
using UnitOfWork;

namespace TfShop.Controllers
{
    [ApiClientAuthorize]
    public sealed partial class AdminV1Controller : Controller
    {
        private const string Purpose = "TFShop.Admin.Session.v1";
        private const int MaxUploadBytes = 24 * 1024 * 1024;
        private const int MaxImageUploadBytes = 3 * 1024 * 1024;
        private static readonly string[] SupportedUploadExtensions = { ".jpg", ".jpeg", ".png", ".mp4", ".webm", ".mp3", ".pdf" };
        private static string MediaRoot => ConfigurationManager.AppSettings["AdminMediaUploadRoot"] ?? Environment.GetEnvironmentVariable("TFSHOP_ADMIN_MEDIA_ROOT");
        private static bool UploadConfigured => !string.IsNullOrWhiteSpace(MediaRoot)
            && Path.IsPathRooted(MediaRoot) && Directory.Exists(MediaRoot);
        private static readonly string[] StaffRoles = { "Admin", "Owner", "Security", "SuperUser", "Support", "Designer" };
        private static readonly string[] MediaRoles = { "Admin", "SuperUser", "Support", "Designer" };
        private static readonly string[] SettingsRoles = { "Admin", "Security", "SuperUser" };
        private static readonly string[] SmsSettingsRoles = { "Admin", "SuperUser" };
        private static readonly string[] EventLogRoles = { "Admin", "Security", "SuperUser" };
        private static readonly string[] ContentTypeRoles = { "Admin", "SuperUser", "Support" };
        private static readonly int[] ProtectedContentTypes = { 0, 1, 2, 3, 5, 7 };
        private static readonly Dictionary<string, int> EditableSettings = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "SettingName", 50 },
            { "WebSiteName", 50 },
            { "WebSiteTitle", 64 },
            { "HomeDescr", 20000 },
            { "StaticContentDomain", 512 },
            { "HasHttps", 0 },
            { "DisplayRootMenu", 0 },
            { "Logo", 0 },
            { "LogoMag", 0 },
            { "Favicon", 0 },
            { "FaviconMag", 0 },
            { "FactorLogo", 0 },
            { "fishCard", 0 },
            { "Address", 2000 },
            { "Tele", 150 },
            { "Mobile", 50 },
            { "PostalCode", 30 },
            { "TaxNumber", 50 },
            { "FooterGoogleMapLatitude", 40 },
            { "FooterGoogleMapLongitude", 40 },
            { "FooterGoogleMapZoom", 10 },
            { "LargeSizeWidth", 6000 },
            { "LargeSizeHeight", 6000 },
            { "MediumSizeWidth", 6000 },
            { "MediumSizeHeight", 6000 },
            { "SmallSizeWidth", 6000 },
            { "SmallSizeHeight", 6000 },
            { "XsmallSizeWidth", 6000 },
            { "XsmallSizeHeight", 6000 },
            { "WaterMark", 0 },
            { "WaterMarkPosition", 8 },
            { "LargeImageWaremark", 0 },
            { "WebSiteMetaDescription", 155 },
            { "WebSiteMetakeyword", 48 },
            { "WebSiteNameMag", 50 },
            { "WebSiteTitleMag", 64 },
            { "WebSiteMetaDescriptionMag", 155 },
            { "WebmasterVerification", 500 },
            { "AnalyticsVerification", 500 },
            { "SMSHourStart", 23 },
            { "SMSHourEnd", 23 },
            { "ShoppingEstelamMinutes", 525600 },
            { "ShoppingPayEstelamMinutes", 525600 },
            { "BonPrice", 2147483647 },
            { "BonExpireDay", 36500 },
            { "OrderRateTitle", 250 },
            { "HelpActiveShowInDefault", 0 },
            { "SiteClosed", 0 },
            { "SiteClosedDescr", 4000 },
        };
        private ApplicationUserManager Users => HttpContext.GetOwinContext().GetUserManager<ApplicationUserManager>();

        private ActionResult Fail(int status)
        {
            Response.Cache.SetNoStore();
            return new HttpStatusCodeResult(status);
        }

        private async Task<Domain.ApplicationUser> Staff(bool media = false)
        {
            var token = Request.Headers["X-Admin-Session"];
            if (string.IsNullOrEmpty(token) || token.Length > 4096) return null;
            string[] claims;
            try
            {
                var bytes = MachineKey.Unprotect(Convert.FromBase64String(token), Purpose);
                if (bytes == null) return null;
                claims = Encoding.UTF8.GetString(bytes).Split('|');
            }
            catch (FormatException) { return null; }
            catch (System.Security.Cryptography.CryptographicException) { return null; }
            long expires;
            if (claims.Length != 3 || !long.TryParse(claims[2], out expires) || expires <= DateTime.UtcNow.Ticks)
                return null;
            var user = await Users.FindByIdAsync(claims[0]);
            if (user == null || user.Disable || user.firstTime || await Users.IsLockedOutAsync(user.Id)
                || !string.Equals(user.SecurityStamp, claims[1], StringComparison.Ordinal))
                return null;
            var roles = await Users.GetRolesAsync(user.Id);
            return roles.Any((media ? MediaRoles : StaffRoles).Contains) ? user : null;
        }

        [HttpPost]
        public async Task<ActionResult> Login(string username, string password)
        {
            Response.Cache.SetNoStore();
            if (string.IsNullOrWhiteSpace(username) || username.Length > 128 ||
                string.IsNullOrEmpty(password) || password.Length > 512)
                return Fail(401);
            var user = await Users.FindByNameAsync(username.Trim());
            if (user == null || user.Disable || user.firstTime || !await Users.GetLockoutEnabledAsync(user.Id)
                || await Users.IsLockedOutAsync(user.Id))
                return Fail(401);
            var roles = await Users.GetRolesAsync(user.Id);
            if (!roles.Any(StaffRoles.Contains) || await Users.GetTwoFactorEnabledAsync(user.Id))
                return Fail(401);
            if (!await Users.CheckPasswordAsync(user, password))
            {
                await Users.AccessFailedAsync(user.Id);
                return Fail(401);
            }
            await Users.ResetAccessFailedCountAsync(user.Id);
            var expires = DateTime.UtcNow.AddMinutes(30);
            var payload = Encoding.UTF8.GetBytes(user.Id + "|" + user.SecurityStamp + "|" + expires.Ticks);
            return Json(new { token = Convert.ToBase64String(MachineKey.Protect(payload, Purpose)) });
        }

        [HttpPost]
        public async Task<ActionResult> ChangePassword(string currentPassword, string newPassword)
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            if (!ModelState.IsValid || string.IsNullOrEmpty(currentPassword) || currentPassword.Length > 512
                || string.IsNullOrEmpty(newPassword) || newPassword.Length > 512 || newPassword == currentPassword)
                return Fail(400);
            if (!await Users.CheckPasswordAsync(user, currentPassword))
            {
                await Users.AccessFailedAsync(user.Id);
                return Fail(422);
            }
            var changed = await Users.ChangePasswordAsync(user.Id, currentPassword, newPassword);
            if (!changed.Succeeded) return Fail(400);
            await Users.ResetAccessFailedCountAsync(user.Id);
            return Json(new { changed = true });
        }

        [HttpGet]
        public async Task<ActionResult> Me()
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            var roles = await Users.GetRolesAsync(user.Id);
            return Json(new {
                name = (user.FirstName + " " + user.LastName).Trim(),
                username = user.UserName,
                roles,
                tools = ToolKeys.Where(key => ToolRole(roles, key) && (key == "tfshow" || ModulePermission.check(user.Id, ToolModule(key), null))).ToList(),
                canReadUsers = roles.Any(UserAdminRoles.Contains) && ModulePermission.check(user.Id, 9, null),
                canReadEventLogs = roles.Any(EventLogRoles.Contains) && ModulePermission.check(user.Id, 13, null),
                smsSections = new[] { "patterns", "templates", "groups", "campaigns", "offers", "settings", "overview", "availability", "cancellation", "survey" }.Where(kind => SmsAllowed(user.Id, roles, kind)).ToArray(),
                canReadSmsAdvertising = new[] { "overview", "patterns", "groups", "campaigns" }.Any(kind => SmsAllowed(user.Id, roles, kind)),
                canReadTags = roles.Any(CommentRoles.Contains) && ModulePermission.check(user.Id, 2, null),
                canReadComments = roles.Any(CommentRoles.Contains) && ModulePermission.check(user.Id, 17, null),
                canCreateComment = roles.Any(CommentRoles.Contains) && ModulePermission.check(user.Id, 17, 1),
                canReadFaqs = roles.Any(FaqRoles.Contains) && ModulePermission.check(user.Id, 1, null),
                canReadContent = roles.Any(EditorialRoles.Contains) && ModulePermission.check(user.Id, 4, null),
                canReadContentTypes = roles.Any(ContentTypeRoles.Contains) && ModulePermission.check(user.Id, 20, null),
                canReadSettings = roles.Any(SettingsRoles.Contains) && ModulePermission.check(user.Id, 1, null),
                canReadMedia = roles.Any(MediaRoles.Contains) && ModulePermission.check(user.Id, 1, null),
                canUploadMedia = UploadConfigured && roles.Any(MediaRoles.Contains) && ModulePermission.check(user.Id, 1, 1),
                canCreateMedia = roles.Any(MediaRoles.Contains) && ModulePermission.check(user.Id, 1, 1),
                canEditMedia = roles.Any(MediaRoles.Contains) && ModulePermission.check(user.Id, 1, 2),
                canDeleteMedia = roles.Any(MediaRoles.Contains) && ModulePermission.check(user.Id, 1, 3)
            }, JsonRequestBehavior.AllowGet);
        }

        private static readonly System.Text.RegularExpressions.Regex LogCredential =
            new System.Text.RegularExpressions.Regex(
                @"(?i)\b(Bearer\s+|[""']?(?:password|pwd|secret|clientsecret|client[_-]secret|api[_-]?key|token|authtoken|authorization)[""']?\s*[:=]\s*)(?:""[^""]*""|'[^']*'|(?:Bearer\s+)?[^\s,;}&]+)",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string EventDescription(string description)
        {
            if (string.IsNullOrEmpty(description)) return "";
            var limited = description.Length > 8000 ? description.Substring(0, 8000) : description;
            var redacted = LogCredential.Replace(limited, "$1[redacted]");
            return redacted.Length > 4000 ? redacted.Substring(0, 4000) + "…" : redacted;
        }

        [HttpGet]
        public async Task<ActionResult> EventLogs(int page = 1, string q = null, string module = null, string actionName = null,
            short? type = null, int? status = null, string method = null, string from = null, string to = null)
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            if (!(await Users.GetRolesAsync(user.Id)).Any(EventLogRoles.Contains) || !ModulePermission.check(user.Id, 13, null)) return Fail(403);
            if (!ModelState.IsValid || page < 1 || page > 10000
                || (q != null && q.Length > 120) || (module != null && module.Length > 50)
                || (actionName != null && actionName.Length > 50) || (type.HasValue && (type.Value < 1 || type.Value > 5))
                || (status.HasValue && (status.Value < 100 || status.Value > 599))
                || (!string.IsNullOrEmpty(method) && method != "GET" && method != "POST")) return Fail(400);

            var start = DateTime.MinValue;
            var end = DateTime.MaxValue;
            const string dateFormat = "yyyy-MM-dd";
            if (!string.IsNullOrEmpty(from) && !DateTime.TryParseExact(from, dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out start))
                return Fail(400);
            if (!string.IsNullOrEmpty(to) && (!DateTime.TryParseExact(to, dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out end)
                || end == DateTime.MaxValue.Date)) return Fail(400);
            if (start > end) return Fail(400);
            if (!string.IsNullOrEmpty(to)) end = end.AddDays(1);
            q = q?.Trim();
            module = module?.Trim();
            actionName = actionName?.Trim();

            const int pageSize = 30;
            using (var uow = new UnitOfWorkClass())
            {
                var logs = uow.EventLogRepository.GetQueryList().AsNoTracking();
                if (!string.IsNullOrEmpty(q))
                    logs = logs.Where(x => x.Description.Contains(q) || x.IP.Contains(q) || x.User.UserName.Contains(q)
                        || x.User.FirstName.Contains(q) || x.User.LastName.Contains(q)
                        || (x.User.FirstName + " " + x.User.LastName).Contains(q));
                if (!string.IsNullOrEmpty(module)) logs = logs.Where(x => x.ControllerName.Contains(module));
                if (!string.IsNullOrEmpty(actionName)) logs = logs.Where(x => x.ActionName.Contains(actionName));
                if (type.HasValue) logs = logs.Where(x => x.LogType == type.Value);
                if (status.HasValue) logs = logs.Where(x => x.StatusCode == status.Value);
                if (!string.IsNullOrEmpty(method))
                {
                    var isGet = method == "GET";
                    logs = logs.Where(x => x.RequestType == isGet);
                }
                if (!string.IsNullOrEmpty(from)) logs = logs.Where(x => x.LogDateTime >= start);
                if (!string.IsNullOrEmpty(to)) logs = logs.Where(x => x.LogDateTime < end);
                var rows = logs.OrderByDescending(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize + 1)
                    .Select(x => new
                    {
                        x.Id, x.ControllerName, x.ActionName, x.LogType, x.RequestType, x.StatusCode,
                        x.LogDateTime, x.IP, x.Description, x.User.FirstName, x.User.LastName, x.User.UserName
                    }).ToList();
                var result = Json(new
                {
                    page, hasNext = rows.Count > pageSize && page < 10000,
                    items = rows.Take(pageSize).Select(x => new
                    {
                        id = x.Id, module = x.ControllerName, action = x.ActionName, type = x.LogType,
                        method = x.RequestType ? "GET" : "POST", status = x.StatusCode, ip = x.IP,
                        at = x.LogDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                        user = (x.FirstName + " " + x.LastName).Trim(),
                        username = x.UserName, description = EventDescription(x.Description)
                    })
                }, JsonRequestBehavior.AllowGet);
                return result;
            }
        }

        private static string ContentTypesWritePath
        {
            get
            {
                var path = ConfigurationManager.AppSettings["AdminThemeXmlPath"];
                return !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) && System.IO.File.Exists(path) ? path : null;
            }
        }

        private static XDocument ReadTheme(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                return XDocument.Load(xml, LoadOptions.PreserveWhitespace);
        }

        private static bool ContentTypeFlag(XElement element, string key) =>
            bool.TryParse((string)element.Element(key), out var value) && value;

        [HttpGet]
        public async Task<ActionResult> ContentTypes()
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            var roles = await Users.GetRolesAsync(user.Id);
            if (!roles.Any(ContentTypeRoles.Contains) || !ModulePermission.check(user.Id, 20, null)) return Fail(403);
            try
            {
                var writable = ContentTypesWritePath;
                var theme = ReadTheme(writable ?? Server.MapPath("~/Content/Xml/Theme.xml"));
                using (var uow = new UnitOfWorkClass())
                {
                    var records = theme.Root.Element("ContentTypes").Elements("ContentType").ToList();
                    var ids = records.Select(x => (int)x.Element("Id")).ToList();
                    var posts = uow.ContentRepository.GetQueryList().Where(x => ids.Contains(x.ContentTypeId))
                        .GroupBy(x => x.ContentTypeId).Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionary(x => x.Id, x => x.Count);
                    var categories = uow.CategoryRepository.GetQueryList().Where(x => x.ContentTypeId.HasValue && ids.Contains(x.ContentTypeId.Value))
                        .GroupBy(x => x.ContentTypeId.Value).Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionary(x => x.Id, x => x.Count);
                    var indexed = uow.SearchEngineElementTypeRepository.GetQueryList()
                        .Where(x => ids.Contains(x.SearchEngineElementTypeID) && x.SearchEngineFacts.Any())
                        .Select(x => x.SearchEngineElementTypeID).ToList();

                    return Json(new
                    {
                        languages = theme.Root.Element("Languages").Elements("Language")
                            .Select(x => new { id = (int)x.Element("Id"), name = (string)x.Element("Name") }),
                        writeConfigured = writable != null,
                        canCreate = writable != null && roles.Contains("SuperUser") && ModulePermission.check(user.Id, 20, 1),
                        canEdit = writable != null && ModulePermission.check(user.Id, 20, 2),
                        canDelete = writable != null && ModulePermission.check(user.Id, 20, 3),
                        items = records.Select(x =>
                        {
                            var id = (int)x.Element("Id");
                            return new
                            {
                                id, name = (string)x.Element("Name"), title = (string)x.Element("Title"),
                                shortName = (string)x.Element("ShortName"), summary = (string)x.Element("Abstract"),
                                languageId = (int)x.Element("LanguageId"), cover = (string)x.Element("Cover"),
                                inSearch = ContentTypeFlag(x, "InSearch"), isVideo = ContentTypeFlag(x, "IsVideo"),
                                isAudio = ContentTypeFlag(x, "IsAudio"), system = ProtectedContentTypes.Contains(id),
                                postCount = posts.TryGetValue(id, out var postCount) ? postCount : 0,
                                categoryCount = categories.TryGetValue(id, out var categoryCount) ? categoryCount : 0,
                                indexed = indexed.Contains(id)
                            };
                        }).ToList()
                    }, JsonRequestBehavior.AllowGet);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException)
            {
                return Fail(503);
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveContentType(string operation, int id, int languageId = 0, string name = null,
            string title = null, string shortName = null, string summary = null, bool inSearch = false,
            bool isVideo = false, bool isAudio = false, string coverId = null, bool confirmed = false)
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            if (!ModelState.IsValid || id < 0 || (operation != "create" && operation != "edit" && operation != "delete")) return Fail(400);
            var roles = await Users.GetRolesAsync(user.Id);
            short permission = operation == "create" ? (short)1 : operation == "edit" ? (short)2 : (short)3;
            if (!roles.Any(ContentTypeRoles.Contains) || !ModulePermission.check(user.Id, 20, permission)
                || (operation == "create" && !roles.Contains("SuperUser"))) return Fail(403);
            if (operation == "delete" && (!confirmed || ProtectedContentTypes.Contains(id))) return Fail(409);
            if (operation == "create" && ProtectedContentTypes.Contains(id)) return Fail(409);
            var path = ContentTypesWritePath;
            if (path == null) return Fail(503);
            name = name?.Trim();
            title = title?.Trim();
            shortName = shortName?.Trim();
            summary = summary?.Trim();
            if (operation != "delete" && (languageId <= 0 || languageId > short.MaxValue ||
                string.IsNullOrEmpty(name) || name.Length > 100 || string.IsNullOrEmpty(title) || title.Length > 200 ||
                string.IsNullOrEmpty(shortName) || shortName.Length > 100 || string.IsNullOrEmpty(summary) || summary.Length > 2000))
                return Fail(400);
            try
            {
                // Serialize new-panel writers before changing the shared legacy XML and search metadata.
                using (var fileLock = new FileStream(path + ".tfadmin.lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                using (var uow = new UnitOfWorkClass())
                using (var transaction = uow.context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                {
                    var theme = ReadTheme(path);
                    var contentTypes = theme.Root.Element("ContentTypes");
                    var current = contentTypes.Elements("ContentType").SingleOrDefault(x => (int)x.Element("Id") == id);
                    if (operation == "create" ? current != null : current == null) return Fail(operation == "create" ? 409 : 404);
                    var searchTypes = uow.SearchEngineElementTypeRepository;
                    var entry = searchTypes.GetByID(id);
                    var inUse = operation != "create" &&
                        (uow.ContentRepository.GetQueryList().Any(x => x.ContentTypeId == id)
                        || uow.CategoryRepository.GetQueryList().Any(x => x.ContentTypeId == id)
                        || searchTypes.GetQueryList().Any(x => x.SearchEngineElementTypeID == id && x.SearchEngineFacts.Any()));
                    if (operation == "delete")
                    {
                        if (inUse || (entry != null && !searchTypes.Delete(entry))) return Fail(409);
                        current.Remove();
                    }
                    else
                    {
                        if (!theme.Root.Element("Languages").Elements("Language").Any(x => (int)x.Element("Id") == languageId)) return Fail(400);
                        if (current != null && (int)current.Element("LanguageId") != languageId &&
                            (inUse || ProtectedContentTypes.Contains(id))) return Fail(409);
                        if (operation == "create" && entry != null) return Fail(409);
                        var cover = "";
                        if (coverId == "keep" && current != null) cover = (string)current.Element("Cover") ?? "";
                        else if (!string.IsNullOrEmpty(coverId))
                        {
                            if (!ModulePermission.check(user.Id, 1, null) || !roles.Any(MediaRoles.Contains)) return Fail(403);
                            if (!Guid.TryParse(coverId, out var attachmentId)) return Fail(400);
                            cover = uow.AttachmentRepository.GetQueryList().Where(x => x.Id == attachmentId && x.IsActive
                                && new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif" }.Contains(x.FileType.FileTypeName.ToLower()))
                                .Select(x => x.FileName).SingleOrDefault();
                            if (string.IsNullOrEmpty(cover)) return Fail(400);
                        }
                        name = CoreLib.Infrastructure.CommonFunctions.CorrectArabianLetter(name);
                        title = CoreLib.Infrastructure.CommonFunctions.CorrectArabianLetter(title);
                        var replacement = new XElement("ContentType", new XElement("Id", id), new XElement("Name", name),
                            new XElement("Title", title), new XElement("LanguageId", languageId), new XElement("Abstract", summary),
                            new XElement("InSearch", inSearch), new XElement("ShortName", shortName), new XElement("IsVideo", isVideo),
                            new XElement("Cover", cover), new XElement("IsAudio", isAudio));
                        if (current == null) contentTypes.Add(replacement);
                        else foreach (var field in replacement.Elements()) current.SetElementValue(field.Name, field.Value);
                        if (entry == null) searchTypes.Insert(new Domain.SearchEngineElementType(id, name, summary, 0, (short)languageId));
                        else
                        {
                            entry.Title = name;
                            entry.Description = summary;
                            entry.LanguageId = (short)languageId;
                            searchTypes.Update(entry);
                        }
                    }
                    var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    var backup = temp + ".bak";
                    try
                    {
                        theme.Save(temp, SaveOptions.DisableFormatting);
                        uow.Save();
                        System.IO.File.Replace(temp, path, backup);
                        try { transaction.Commit(); }
                        catch
                        {
                            System.IO.File.Replace(backup, path, null);
                            throw;
                        }
                        TryDeleteThemeTemp(backup);
                    }
                    finally { TryDeleteThemeTemp(temp); }
                    return Json(new { id });
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException
                || ex is System.Data.Entity.Infrastructure.DbUpdateException || ex is System.Data.SqlClient.SqlException)
            {
                return Fail(503);
            }
        }

        private static void TryDeleteThemeTemp(string path)
        {
            try { System.IO.File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool CanManageSenders(IList<string> roles, string kind)
        {
            return kind == "email" ? roles.Any(SettingsRoles.Contains)
                : kind == "sms" && roles.Any(SmsSettingsRoles.Contains);
        }

        [HttpGet]
        public async Task<ActionResult> NotificationSenders(string kind)
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            if (!CanManageSenders(await Users.GetRolesAsync(user.Id), kind) ||
                !ModulePermission.check(user.Id, 1, null)) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                object items = kind == "email"
                    ? (object)uow.EmailsenderRepository.GetQueryList().AsNoTracking()
                        .OrderBy(x => x.DisplaySort).ThenBy(x => x.Id).Select(x => new
                        {
                            id = x.Id, email = x.Email, host = x.MailServer, port = x.Port,
                            settingId = x.SettingId, active = x.IsActive, priority = x.DisplaySort
                        }).ToList()
                    : uow.SmssenderRepository.GetQueryList().AsNoTracking().OrderBy(x => x.DisplaySort).ThenBy(x => x.Id).Select(x => new
                        {
                            id = x.Id, username = x.Username, domain = x.DomainName, company = x.CompanyId,
                            settingId = x.SettingId, active = x.IsActive, isPublic = x.IsPublic, priority = x.DisplaySort
                        }).ToList();
                var settings = uow.SettingRepository.GetQueryList().AsNoTracking().OrderBy(x => x.Id)
                    .Select(x => new { id = x.Id, name = x.SettingName }).ToList();
                return Json(new
                {
                    items, settings,
                    canCreate = ModulePermission.check(user.Id, 1, 1),
                    canEdit = ModulePermission.check(user.Id, 1, 2),
                    canDelete = kind == "sms" && ModulePermission.check(user.Id, 1, 3)
                }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveNotificationSender(string kind, string operation, int id = 0, int settingId = 0,
            bool active = false, int priority = 0, string password = null, string email = null, string host = null,
            int port = 0, string username = null, string sender = null, string domain = null,
            short company = 0, bool isPublic = false, bool confirmed = false)
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            if (!ModelState.IsValid || (operation != "create" && operation != "edit" && operation != "delete") ||
                (operation == "create" ? id != 0 : id <= 0)) return Fail(400);
            short permission = operation == "create" ? (short)1 : operation == "edit" ? (short)2 : (short)3;
            if (!CanManageSenders(await Users.GetRolesAsync(user.Id), kind) ||
                !ModulePermission.check(user.Id, 1, permission) || (operation == "delete" && kind != "sms")) return Fail(403);
            var creating = operation == "create";
            if (operation != "delete" && (settingId <= 0 || priority < 0 ||
                (password != null && (password.Length > 512 || password.Any(char.IsControl))) ||
                (creating && string.IsNullOrEmpty(password)))) return Fail(400);

            email = email?.Trim();
            host = host?.Trim();
            username = username?.Trim();
            sender = sender?.Trim();
            domain = domain?.Trim();
            try
            {
                using (var uow = new UnitOfWorkClass())
                {
                    if (operation != "delete" && !uow.SettingRepository.GetQueryList().Any(x => x.Id == settingId)) return Fail(400);
                    if (kind == "email")
                    {
                        if (string.IsNullOrEmpty(email) || email.Length > 255 || !new EmailAddressAttribute().IsValid(email) ||
                            string.IsNullOrEmpty(host) || host.Length > 253 || Uri.CheckHostName(host) != UriHostNameType.Dns ||
                            port < 1 || port > 65535) return Fail(400);
                        var repository = uow.EmailsenderRepository;
                        var row = creating ? new Domain.EmailSender() : repository.GetByID(id);
                        if (row == null) return Fail(404);
                        row.Email = email;
                        row.MailServer = host;
                        row.Port = port;
                        row.SettingId = settingId;
                        row.IsActive = active;
                        row.DisplaySort = priority;
                        if (!string.IsNullOrEmpty(password))
                        {
                            row.Password = password;
                            row.EncryptPassword();
                        }
                        if (creating) repository.Insert(row);
                        else repository.Update(row);
                    }
                    else
                    {
                        var repository = uow.SmssenderRepository;
                        var row = creating ? new Domain.SmsSender() : repository.GetByID(id);
                        if (row == null) return Fail(404);
                        if (operation == "delete")
                        {
                            if (!confirmed || row.IsActive || !repository.Delete(row)) return Fail(409);
                        }
                        else
                        {
                            var credentialsChanged = creating || row.CompanyId != company || row.Username != username;
                            if (company < 1 || company > 3 || string.IsNullOrEmpty(username) || username.Length > 50 ||
                                username.Any(char.IsControl) || (domain != null && (domain.Length > 255 || domain.Any(char.IsControl))) ||
                                (sender != null && (sender.Length > 512 || sender.Any(char.IsWhiteSpace) || sender.Any(char.IsControl))) ||
                                (credentialsChanged && (string.IsNullOrEmpty(sender) || string.IsNullOrEmpty(password)))) return Fail(400);
                            row.CompanyId = company;
                            row.Username = username;
                            row.DomainName = domain;
                            row.SettingId = settingId;
                            row.IsActive = active;
                            row.DisplaySort = priority;
                            row.IsPublic = isPublic;
                            if (!string.IsNullOrEmpty(sender)) row.SenderNumber = sender;
                            if (!string.IsNullOrEmpty(password))
                            {
                                row.Password = password;
                                row.EncryptPassword();
                            }
                            if (creating) repository.Insert(row);
                            else repository.Update(row);
                        }
                    }
                    uow.Save();
                }
                return Json(new { saved = true });
            }
            catch (System.Data.Entity.Infrastructure.DbUpdateException)
            {
                return Fail(409);
            }
        }

        [HttpGet]
        public async Task<ActionResult> Settings()
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            var roles = await Users.GetRolesAsync(user.Id);
            if (!roles.Any(SettingsRoles.Contains) || !ModulePermission.check(user.Id, 1, null)) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var settings = uow.SettingRepository.GetQueryList().AsNoTracking().SingleOrDefault(x => x.LanguageId == 1);
                if (settings == null) return Fail(404);
                var values = EditableSettings.Keys.ToDictionary(k => k, k => typeof(Domain.Setting).GetProperty(k).GetValue(settings));
                return Json(new { values, canEdit = ModulePermission.check(user.Id, 1, 2) }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveSettings()
        {
            Response.Cache.SetNoStore();
            var user = await Staff();
            if (user == null) return Fail(401);
            if (!(await Users.GetRolesAsync(user.Id)).Any(SettingsRoles.Contains) || !ModulePermission.check(user.Id, 1, 2))
                return Fail(403);
            var fields = Request.Form;
            if (fields.Count < 1 || fields.AllKeys.Any(k => k == null || !EditableSettings.ContainsKey(k))) return Fail(400);

            using (var uow = new UnitOfWorkClass())
            {
                var settings = uow.SettingRepository.GetQueryList().SingleOrDefault(x => x.LanguageId == 1);
                if (settings == null) return Fail(404);
                foreach (var key in fields.AllKeys)
                {
                    if (fields.GetValues(key).Length != 1) return Fail(400);
                    var raw = fields[key].Trim();
                    var field = typeof(Domain.Setting).GetProperty(key);
                    object value;
                    if (field.PropertyType == typeof(bool))
                    {
                        if (!bool.TryParse(raw, out var enabled)) return Fail(400);
                        value = enabled;
                    }
                    else if (field.PropertyType == typeof(int))
                    {
                        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                            || number < 0 || number > EditableSettings[key]) return Fail(400);
                        value = number;
                    }
                    else if (field.PropertyType == typeof(Guid?))
                    {
                        if (raw.Length == 0) value = null;
                        else
                        {
                            if (!Guid.TryParse(raw, out var id) || !uow.AttachmentRepository.GetQueryList().Any(x =>
                                x.Id == id && x.IsActive && x.FileType != null &&
                                new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".ico", ".avif" }
                                    .Contains(x.FileType.FileTypeName.ToLower()))) return Fail(400);
                            value = id;
                        }
                    }
                    else
                    {
                        if (raw.Length > EditableSettings[key]) return Fail(400);
                        if (key == "StaticContentDomain" && raw.Length > 0 &&
                            (!Uri.TryCreate(raw, UriKind.Absolute, out var origin) || origin.Scheme != Uri.UriSchemeHttps
                             || !string.IsNullOrEmpty(origin.UserInfo) || origin.AbsolutePath != "/" ||
                             origin.Query.Length > 0 || origin.Fragment.Length > 0)) return Fail(400);
                        value = raw;
                    }
                    if (!Validator.TryValidateProperty(value, new ValidationContext(settings) { MemberName = key }, null))
                        return Fail(400);
                    field.SetValue(settings, value);
                }
                uow.Save();
                TfShop.Infrastructure.EventLog.Logger.Add(1, "AdminV1", "SaveSettings", true, 200,
                    string.Join(",", fields.AllKeys), DateTime.Now, user.Id);
                return Json(new { saved = true });
            }
        }

        [HttpGet]
        public async Task<ActionResult> Media(int? folderId, string q = null, int page = 1, string kind = null, bool unused = false, bool? watermark = null, bool picker = false)
        {
            Response.Cache.SetNoStore();
            var staff = await Staff(true);
            if (staff == null || !ModulePermission.check(staff.Id, 1, null)) return Fail(403);
            if (page < 1 || page > 10000 || (q != null && q.Length > 120)) return Fail(400);

            using (var uow = new UnitOfWorkClass())
            {
                var folderQuery = uow.FolderRepository.GetQueryList().AsNoTracking();
                var folder = folderId.GetValueOrDefault() > 0 ? folderQuery.Where(x => x.Id == folderId)
                    .Select(x => new { x.Id, x.FolderName, ParentId = x.FolderID }).FirstOrDefault() : null;
                if (folderId.GetValueOrDefault() > 0 && folder == null) return Fail(404);
                var files = uow.AttachmentRepository.GetQueryList().AsNoTracking();
                var totals = (picker ? files.Where(x => false) : files).GroupBy(x => x.FolderId)
                    .Select(group => new { FolderId = group.Key, Count = group.Count() }).ToList();
                var folderCounts = totals.Where(x => x.FolderId.HasValue)
                    .ToDictionary(x => x.FolderId.Value, x => x.Count);
                var folders = folderQuery.OrderBy(x => x.FolderName).ThenBy(x => x.Id)
                    .Select(x => new { x.Id, x.FolderName, ParentId = x.FolderID }).ToList()
                    .Select(x => new { x.Id, x.FolderName, x.ParentId, FileCount = folderCounts.TryGetValue(x.Id, out var count) ? count : 0 });
                if (!string.IsNullOrWhiteSpace(q))
                {
                    q = q.Trim();
                    var exactDate = DateTime.TryParseExact(q, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                        && date >= new DateTime(1753, 1, 1) && date < DateTime.MaxValue.Date;
                    if (exactDate)
                    {
                        var next = date.AddDays(1);
                        files = files.Where(x => x.InsertDate >= date && x.InsertDate < next);
                    }
                    else foreach (var part in q.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Take(8))
                    {
                        var term = part.Replace('ي', 'ی').Replace('ك', 'ک');
                        var numeric = int.TryParse(term, out var value) && value >= 0;
                        var guid = Guid.TryParse(term, out var fileId);
                        files = files.Where(x => x.Title.Replace("ي", "ی").Replace("ك", "ک").Contains(term)
                            || x.FileName.Contains(term) || x.FileType.FileTypeName.Contains(term)
                            || x.Folder.FolderName.Replace("ي", "ی").Replace("ك", "ک").Contains(term)
                            || (x.User.FirstName + " " + x.User.LastName).Replace("ي", "ی").Replace("ك", "ک").Contains(term)
                            || x.User.UserName.Contains(term) || (numeric && (x.Capacity == value || x.UseCount == value))
                            || (guid && x.Id == fileId));
                    }
                }
                if (picker) files = files.Where(x => x.IsActive);
                if (folderId == 0) files = files.Where(x => x.FolderId == null);
                else if (folderId.HasValue) files = files.Where(x => x.FolderId == folderId);
                if (unused) files = files.Where(x => x.UseCount == 0);
                if (watermark.HasValue) files = files.Where(x => x.HasWatermark == watermark.Value);
                if (!string.IsNullOrEmpty(kind))
                {
                    string[] extensions;
                    switch (kind)
                    {
                        case "image": extensions = new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif", ".svg", ".ico" }; break;
                        case "raster": extensions = new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif" }; break;
                        case "video": extensions = new[] { ".mp4", ".webm", ".mov", ".m4v" }; break;
                        case "document": extensions = new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".txt" }; break;
                        case "audio": extensions = new[] { ".mp3", ".wav", ".ogg", ".m4a", ".aac" }; break;
                        default: return Fail(400);
                    }
                    files = files.Where(x => extensions.Contains(x.FileType.FileTypeName.ToLower()));
                }
                var total = picker ? (int?)null : files.Count();
                var rows = files.OrderByDescending(x => x.InsertDate).ThenBy(x => x.Id)
                    .Skip((page - 1) * 24).Take(25)
                    .Select(x => new { x.Id, x.Title, x.FileName, x.IsActive, x.UseCount, x.Capacity,
                        x.HasWatermark, x.HasMultiSize, x.InsertDate, MimeTypeName = x.FileType.FileTypeName,
                        FolderName = x.Folder.FolderName, Uploader = x.User.FirstName + " " + x.User.LastName }).ToList();
                var registered = uow.FiletypeRepository.GetQueryList().AsNoTracking()
                    .OrderBy(x => x.FileTypeName).Select(x => x.FileTypeName).ToList();
                return Json(new { folder, folders, registeredExtensions = registered,
                    supportedExtensions = SupportedUploadExtensions,
                    uploadExtensions = registered.Intersect(SupportedUploadExtensions, StringComparer.OrdinalIgnoreCase),
                    canUpload = picker && UploadConfigured && ModulePermission.check(staff.Id, 1, 1),
                    uploadLimits = new { image = MaxImageUploadBytes, other = MaxUploadBytes },
                    allCount = totals.Sum(x => x.Count),
                    unfiledCount = totals.Where(x => !x.FolderId.HasValue).Sum(x => x.Count),
                    files = rows.Take(24).Select(x => new { x.Id, x.Title, x.FileName, x.IsActive, x.UseCount, x.Capacity,
                        x.HasWatermark, x.HasMultiSize, x.MimeTypeName, x.FolderName, x.Uploader,
                        UploadedAt = x.InsertDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }),
                    total, hasNext = rows.Count > 24 }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost]
        public async Task<ActionResult> MediaFolder(string operation, int? id, string name, int? parentId)
        {
            Response.Cache.SetNoStore();
            if (!ModelState.IsValid || (operation != "create" && operation != "edit" && operation != "delete")
                || (operation != "create" && (!id.HasValue || id.Value <= 0))
                || (parentId.HasValue && parentId.Value <= 0)) return Fail(400);
            name = name?.Trim();
            if (operation != "delete" && (string.IsNullOrEmpty(name) || name.Length > 50 || name.Any(char.IsControl)))
                return Fail(400);
            var user = await Staff(true);
            short permission = operation == "create" ? (short)1 : operation == "edit" ? (short)2 : (short)3;
            if (user == null || !ModulePermission.check(user.Id, 1, permission)) return Fail(403);

            try
            {
                using (var uow = new UnitOfWorkClass())
                using (var transaction = uow.context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                {
                    var folders = uow.FolderRepository.GetQueryList();
                    var folder = operation == "create" ? null : folders.SingleOrDefault(x => x.Id == id);
                    if (operation != "create" && folder == null) return Fail(404);
                    if (operation == "delete")
                    {
                        if (folders.Any(x => x.FolderID == id)
                            || uow.AttachmentRepository.GetQueryList().Any(x => x.FolderId == id))
                            return Fail(409);
                        if (!uow.FolderRepository.Delete(folder)) return Fail(409);
                    }
                    else
                    {
                        var ancestor = parentId;
                        var visited = new HashSet<int>();
                        while (ancestor.HasValue)
                        {
                            if (ancestor == id || !visited.Add(ancestor.Value)) return Fail(409);
                            var key = ancestor.Value;
                            var parent = folders.Where(x => x.Id == key).Select(x => new { x.FolderID }).SingleOrDefault();
                            if (parent == null) return Fail(404);
                            ancestor = parent.FolderID;
                        }
                        var currentId = folder?.Id ?? 0;
                        if (folders.Any(x => x.Id != currentId && x.FolderID == parentId && x.FolderName == name))
                            return Fail(409);
                        if (folder == null)
                        {
                            folder = new Domain.Folder { FolderName = name, FolderID = parentId, LanguageId = 1 };
                            uow.FolderRepository.Insert(folder);
                        }
                        else
                        {
                            folder.FolderName = name;
                            folder.FolderID = parentId;
                            uow.FolderRepository.Update(folder);
                        }
                    }
                    uow.Save();
                    transaction.Commit();
                    return Json(new { id = operation == "delete" ? (int?)null : folder.Id });
                }
            }
            catch (System.Data.Entity.Infrastructure.DbUpdateException) { return Fail(409); }
        }

        [HttpPost]
        public async Task<ActionResult> MediaExtension(string operation, string extension)
        {
            Response.Cache.SetNoStore();
            if (!ModelState.IsValid || (operation != "add" && operation != "delete")) return Fail(400);
            extension = "." + (extension ?? "").Trim().TrimStart('.').ToLowerInvariant();
            if (!SupportedUploadExtensions.Contains(extension)) return Fail(415);
            var user = await Staff(true);
            short permission = operation == "add" ? (short)1 : (short)3;
            if (user == null || !ModulePermission.check(user.Id, 1, permission)) return Fail(403);
            try
            {
                using (var uow = new UnitOfWorkClass())
                using (var transaction = uow.context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                {
                    var entry = uow.FiletypeRepository.GetQueryList()
                        .SingleOrDefault(x => x.FileTypeName.ToLower() == extension);
                    if (operation == "add")
                    {
                        if (entry != null) return Fail(409);
                        uow.FiletypeRepository.Insert(new Domain.FileType { FileTypeName = extension });
                    }
                    else
                    {
                        if (entry == null) return Fail(404);
                        if (uow.AttachmentRepository.GetQueryList().Any(x => x.FileTypeId == entry.Id)
                            || !uow.FiletypeRepository.Delete(entry)) return Fail(409);
                    }
                    uow.Save();
                    transaction.Commit();
                    return Json(new { extension });
                }
            }
            catch (System.Data.Entity.Infrastructure.DbUpdateException) { return Fail(409); }
        }

        private static bool ValidMediaHeader(string extension, Stream input)
        {
            var bytes = new byte[256];
            var count = 0;
            while (count < bytes.Length)
            {
                var read = input.Read(bytes, count, bytes.Length - count);
                if (read == 0) break;
                count += read;
            }
            switch (extension)
            {
                case ".mp4": return count >= 16 && Encoding.ASCII.GetString(bytes, 4, 4) == "ftyp";
                case ".webm": return count >= 12 && bytes[0] == 0x1a && bytes[1] == 0x45 && bytes[2] == 0xdf && bytes[3] == 0xa3 &&
                    Encoding.ASCII.GetString(bytes, 4, count - 4).IndexOf("webm", StringComparison.Ordinal) >= 0;
                case ".mp3": return count >= 4 && (Encoding.ASCII.GetString(bytes, 0, 3) == "ID3" ||
                    bytes[0] == 0xff && (bytes[1] & 0xe6) == 0xe2 && (bytes[2] & 0xf0) != 0xf0);
                case ".pdf": return count >= 8 && Encoding.ASCII.GetString(bytes, 0, 5) == "%PDF-";
                default: return false;
            }
        }

        [HttpPost]
        public async Task<ActionResult> Upload(int? folderId, string title, HttpPostedFileBase file)
        {
            Response.Cache.SetNoStore();
            var user = await Staff(true);
            if (user == null || !ModulePermission.check(user.Id, 1, 1)) return Fail(403);
            if (!UploadConfigured) return Fail(503);
            title = title?.Trim();
            if (!ModelState.IsValid || string.IsNullOrEmpty(title) || title.Length > 120 || file == null
                || file.ContentLength <= 0 || file.ContentLength > MaxUploadBytes) return Fail(400);

            var root = Path.GetFullPath(MediaRoot);
            byte[] encoded = null;
            var extension = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
            if (!SupportedUploadExtensions.Contains(extension)) return Fail(415);
            var isImage = extension == ".jpg" || extension == ".jpeg" || extension == ".png";
            if (isImage && file.ContentLength > MaxImageUploadBytes) return Fail(413);
            try
            {
                if (!isImage)
                {
                    if (!file.InputStream.CanSeek || !ValidMediaHeader(extension, file.InputStream)) return Fail(415);
                    file.InputStream.Position = 0;
                }
                else using (var input = new MemoryStream())
                {
                    file.InputStream.CopyTo(input);
                    if (input.Length > MaxImageUploadBytes) return Fail(400);
                    input.Position = 0;
                    var info = Image.Identify(input, out var format);
                    if (info == null || info.Width > 6000 || info.Height > 6000
                        || (long)info.Width * info.Height > 16000000) return Fail(400);
                    var isJpeg = string.Equals(format?.Name, "JPEG", StringComparison.OrdinalIgnoreCase);
                    if (!isJpeg && !string.Equals(format?.Name, "PNG", StringComparison.OrdinalIgnoreCase)) return Fail(415);
                    if (isJpeg != (extension == ".jpg" || extension == ".jpeg")) return Fail(415);
                    input.Position = 0;
                    using (var image = Image.Load(input))
                    using (var output = new MemoryStream())
                    {
                        if (image.Frames.Count != 1) return Fail(415);
                        image.Metadata.ExifProfile = null;
                        image.Metadata.IccProfile = null;
                        image.Metadata.XmpProfile = null;
                        if (isJpeg) image.Save(output, new JpegEncoder { Quality = 88 });
                        else image.Save(output, new PngEncoder());
                        if (output.Length > 12 * 1024 * 1024) return Fail(400);
                        encoded = output.ToArray();
                    }
                }
            }
            catch (UnknownImageFormatException) { return Fail(415); }
            catch (InvalidImageContentException) { return Fail(400); }

            using (var uow = new UnitOfWorkClass())
            {
                if (folderId.HasValue && !uow.FolderRepository.GetQueryList().Any(x => x.Id == folderId))
                    return Fail(404);
                var fileType = uow.FiletypeRepository.GetQueryList()
                    .FirstOrDefault(x => x.FileTypeName.ToLower() == extension);
                if (fileType == null) return Fail(415);
                var attachment = new Domain.attachment {
                    Title = title, FileTypeId = fileType.Id, FolderId = folderId,
                    LanguageId = 1, UserId = user.Id, Capacity = ((encoded?.Length ?? file.ContentLength) + 1023) / 1024
                };
                attachment.FileName = "LG_" + attachment.Id + extension;
                var path = Path.Combine(root, attachment.FileName);
                var created = false;
                try
                {
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created = true;
                        if (encoded == null) file.InputStream.CopyTo(output);
                        else output.Write(encoded, 0, encoded.Length);
                    }
                    uow.AttachmentRepository.Insert(attachment);
                    uow.Save();
                }
                catch
                {
                    if (created)
                    {
                        try { System.IO.File.Delete(path); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    throw;
                }
                return Json(new { attachment.Id, attachment.FileName });
            }
        }
    }
}
