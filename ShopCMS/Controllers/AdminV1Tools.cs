using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Mvc;
using System.Xml;
using System.Xml.Linq;
using CoreLib.Infrastructure;
using Domain;
using Microsoft.AspNet.Identity;
using Newtonsoft.Json.Linq;
using TfShop.Infrastructure.Security;
using UnitOfWork;

namespace TfShop.Controllers
{
    public sealed partial class AdminV1Controller
    {
        private static readonly string[] ToolKeys = { "socials", "menus", "sliders", "tfshow", "popups" };
        private static readonly HttpClient AparatClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 512 * 1024 };
        private static int ToolModule(string key) => key == "socials" ? 3 : key == "popups" ? 1 : 6;

        private static bool ToolRole(IList<string> roles, string key) =>
            roles.Contains("Admin") || roles.Contains("SuperUser") ||
            (key == "popups" ? roles.Contains("Security") || roles.Contains("Designer")
                : roles.Contains("Support") || (key != "socials" && roles.Contains("Designer")));

        private async Task<ApplicationUser> ToolStaff(string key, short? access = null)
        {
            if (key == "slides") key = "sliders";
            if (!ToolKeys.Contains(key)) return null;
            var user = await Staff();
            if (user == null || !ToolRole(await Users.GetRolesAsync(user.Id), key)) return null;
            var module = key == "popups" && access == 3 ? 23 : ToolModule(key);
            return key == "tfshow" || ModulePermission.check(user.Id, module, access) ? user : null;
        }

        public sealed class ToolRecord
        {
            public int Id { get; set; }
            public int? Parent { get; set; }
            public string Title { get; set; }
            public string Link { get; set; }
            public string FinalLink { get; set; }
            public string Icon { get; set; }
            public int? Language { get; set; }
            public int? Place { get; set; }
            public int? Type { get; set; }
            public string Target { get; set; }
            public int? TargetId { get; set; }
            public Guid? TargetFile { get; set; }
            public int Sort { get; set; }
            public bool Active { get; set; }
            public int Children { get; set; }
            public Guid? Cover { get; set; }
            public string CoverFile { get; set; }
            public Guid? HomeCover { get; set; }
            public string HomeFile { get; set; }
            public Guid? Video { get; set; }
            public string VideoFile { get; set; }
            public string Aparat { get; set; }
            public string Poster { get; set; }
            public int? Duration { get; set; }
            public string Caption { get; set; }
            public string ButtonTitle { get; set; }
            public string ButtonUrl { get; set; }
            public DateTime? Start { get; set; }
            public DateTime? End { get; set; }
            public DateTime? Timer { get; set; }
            public string StartText => Start?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
            public string EndText => End?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
            public string TimerText => Timer?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
            public int? Position { get; set; }
            public int? TimerWidth { get; set; }
            public string Color { get; set; }
            public string Message { get; set; }
            public bool Rich { get; set; }
            public int Repeat { get; set; }
        }

        private static IQueryable<ToolRecord> ToolRows(UnitOfWorkClass uow, string key, int? parent)
        {
            switch (key)
            {
                case "socials": return uow.SocialRepository.GetQueryList().AsNoTracking().Select(x => new ToolRecord {
                    Id = x.Id, Title = x.Title, Link = x.Link, Icon = x.Icon, Language = x.LanguageId, Sort = x.DisplaySort,
                    Active = x.IsActive, Cover = x.Cover, CoverFile = x.attachment.FileName });
                case "menus": return uow.MenuRepository.GetQueryList().AsNoTracking().Where(x => x.MenuID == parent).Select(x => new ToolRecord {
                    Id = x.Id, Parent = x.MenuID, Title = x.Title, Link = x.OffLink, FinalLink = x.FinalLink, Icon = x.icon,
                    Language = x.LanguageId, Place = x.PlaceShow, Type = x.TypeId, TargetId = x.LinkId, TargetFile = x.LinkUniqIdentifier, Sort = x.DisplaySort,
                    Active = x.IsActive, Cover = x.Cover, CoverFile = x.attachment.FileName, HomeCover = x.HomeCover,
                    HomeFile = x.Homeattachment.FileName, Children = x.ChildMenu.Count() });
                case "sliders": return uow.SliderRepository.GetQueryList().AsNoTracking().Select(x => new ToolRecord {
                    Id = x.Id, Title = x.Title, Language = x.LanguageId, Type = x.TypeId, TargetId = x.LinkId,
                    Sort = x.DisplaySort, Active = x.IsActive, Children = x.SliderImages.Count() });
                case "slides": return uow.SliderImageRepository.GetQueryList().AsNoTracking().Where(x => x.SliderId == parent).Select(x => new ToolRecord {
                    Id = x.Id, Parent = x.SliderId, Title = x.Title, Link = x.Link, Cover = x.Cover, CoverFile = x.attachment.FileName,
                    Sort = x.DisplaySort, Active = x.Setting == null || x.Setting.IsActive, Video = x.Setting.VideoId, VideoFile = x.Setting.Video.FileName,
                    Start = x.Setting.StartAt, End = x.Setting.EndAt, Timer = x.ExpireDate, Position = (int?)x.SliderTimerPosition,
                    TimerWidth = (int?)x.SliderTimerWidth, Color = x.color });
                case "tfshow": return uow.TfShowVideoRepository.GetQueryList().AsNoTracking().Select(x => new ToolRecord {
                    Id = x.Id, Title = x.Title, Sort = x.DisplaySort, Active = x.IsActive, Cover = x.CoverId, CoverFile = x.Cover.FileName,
                    Video = x.VideoId, VideoFile = x.Video.FileName, Aparat = x.AparatHash, Poster = x.PosterUrl, Duration = x.DurationSeconds,
                    Caption = x.Caption, ButtonTitle = x.ButtonTitle, ButtonUrl = x.ButtonUrl });
                default: return uow.PopUpRepository.GetQueryList().AsNoTracking().Select(x => new ToolRecord {
                    Id = x.Id, Title = x.Title, Language = x.LanguageId, Type = (int)x.TypeId, TargetId = x.LinkId,
                    Active = x.IsActive, Message = x.PopUpMessage, Rich = x.PopUpType, Repeat = x.CountViewPerDay,
                    Start = x.StartDate, End = x.ExpireDate, Sort = x.Id });
            }
        }

        [HttpGet]
        public async Task<ActionResult> ToolRecords(string key, int? parent = null, int page = 1, string q = null, int? language = null, int? place = null, int? pageType = null)
        {
            Response.Cache.SetNoStore();
            var actor = await ToolStaff(key);
            if (actor == null) return Fail(403);
            if (!ModelState.IsValid || page < 1 || page > 10000 || q?.Length > 120 || parent < 1) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var heading = key == "slides" ? uow.SliderRepository.GetQueryList().Where(x => x.Id == parent).Select(x => x.Title).FirstOrDefault()
                    : key == "menus" && parent.HasValue ? uow.MenuRepository.GetQueryList().Where(x => x.Id == parent).Select(x => x.Title).FirstOrDefault() : "";
                if (heading == null) return Fail(404);
                var rows = ToolRows(uow, key, parent);
                if (!string.IsNullOrWhiteSpace(q)) rows = rows.Where(x => x.Title.Contains(q));
                if (language.HasValue) rows = rows.Where(x => x.Language == language);
                if (place.HasValue && key == "menus") rows = rows.Where(x => x.Place == place);
                if (pageType.HasValue && (key == "popups" || key == "sliders")) rows = rows.Where(x => x.Type == pageType);
                const int size = 40;
                var items = (key == "popups" ? rows.OrderByDescending(x => x.Id) : rows.OrderBy(x => x.Sort).ThenBy(x => x.Id))
                    .Skip((page - 1) * size).Take(size + 1).ToList();
                foreach (var item in items.Take(size))
                {
                    item.Target = item.TargetFile?.ToString() ?? item.TargetId?.ToString(CultureInfo.InvariantCulture);
                    if (key == "popups" && !item.Rich)
                    {
                        var img = Regex.Match(item.Message ?? "", @"\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                        if (img.Success)
                        {
                            var src = System.Web.HttpUtility.HtmlDecode(img.Groups[1].Value);
                            var marker = "/UploadFiles/";
                            var index = src.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                            if (index >= 0)
                            {
                                var filename = Uri.UnescapeDataString(src.Substring(index + marker.Length));
                                var file = uow.context.attachments.AsNoTracking().FirstOrDefault(x => x.FileName == filename);
                                if (file != null) { item.Cover = file.Id; item.CoverFile = file.FileName; }
                            }
                        }
                        var link = Regex.Match(item.Message ?? "", @"\bhref\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                        if (link.Success) item.Link = System.Web.HttpUtility.HtmlDecode(link.Groups[1].Value);
                    }
                }
                var languages = uow.SettingRepository.GetQueryList().AsNoTracking().Where(x => x.LanguageId != null)
                    .OrderBy(x => x.LanguageId).Select(x => new { id = x.LanguageId, name = x.SettingName }).ToList();
                var upper = key == "menus" && parent.HasValue ? uow.MenuRepository.GetQueryList().Where(x => x.Id == parent).Select(x => x.MenuID).FirstOrDefault() : null;
                return Json(new { items = items.Take(size), parent, upper, heading, page, hasNext = items.Count > size && page < 10000, languages,
                    canCreate = key == "tfshow" || ModulePermission.check(actor.Id, ToolModule(key), 1), canEdit = key == "tfshow" || ModulePermission.check(actor.Id, ToolModule(key), 2),
                    canDelete = key == "tfshow" || ModulePermission.check(actor.Id, key == "popups" ? 23 : ToolModule(key), 3) }, JsonRequestBehavior.AllowGet);
            }
        }

        private sealed class ToolTarget { public int Id { get; set; } public string Title { get; set; } }

        private static string TargetGroup(string key, int type)
        {
            switch (key)
            {
                case "menus": return new Dictionary<int, string> { [1]="content",[2]="file",[3]="category",[4]="tag",[5]="slider",[6]="social",[7]="type",[8]="product-category",[9]="none",[10]="attribute",[11]="page",[12]="none",[13]="product-category" }.TryGetValue(type, out var menu) ? menu : null;
                case "sliders": return new Dictionary<int, string> { [0]="none",[1]="content",[2]="category",[3]="tag",[4]="product-category",[5]="gallery",[6]="type",[7]="page" }.TryGetValue(type, out var slider) ? slider : null;
                case "popups": return new Dictionary<int, string> { [0]="none",[1]="type",[2]="category",[3]="content",[4]="tag",[5]="product-category",[6]="product-category",[7]="brand",[8]="product" }.TryGetValue(type, out var popup) ? popup : null;
                default: return null;
            }
        }

        private static IQueryable<ToolTarget> ToolTargetsQuery(UnitOfWorkClass uow, string group)
        {
            switch (group)
            {
                case "content": return uow.ContentRepository.GetQueryList().Where(x => x.ContentTypeId != 0).Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                case "gallery": return uow.context.GalleryCategories.Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                case "page":
                return uow.ContentRepository.GetQueryList().Where(x => x.ContentTypeId == 0).Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                case "category": return uow.context.Categories.Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                case "tag": return uow.context.Tags.Select(x => new ToolTarget { Id = x.Id, Title = x.TagName });
                case "social": return uow.context.Socials.Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                case "slider": return uow.context.Sliders.Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                case "product-category": return uow.context.ProductCategories.Select(x => new ToolTarget { Id = x.Id, Title = x.Title ?? x.Name });
                case "brand": return uow.context.Brands.Select(x => new ToolTarget { Id = x.Id, Title = x.PersianName ?? x.Name });
                case "parent-menu": return uow.context.Menus.Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                case "attribute": return uow.context.ProductAttributes.Select(x => new ToolTarget { Id = x.Id, Title = x.Title ?? x.Name });
                case "product": return uow.context.Products.Select(x => new ToolTarget { Id = x.Id, Title = x.Title });
                default: return null;
            }
        }

        private List<ToolTarget> ToolContentTypes()
        {
            var theme = ReadTheme(ContentTypesWritePath ?? Server.MapPath("~/Content/Xml/Theme.xml"));
            return theme.Root.Element("ContentTypes").Elements("ContentType")
                .Select(x => new ToolTarget { Id = (int)x.Element("Id"), Title = (string)x.Element("Title") }).ToList();
        }

        [HttpGet]
        public async Task<ActionResult> ToolTargets(string key, int type, string q = null, int? id = null)
        {
            Response.Cache.SetNoStore();
            if (await ToolStaff(key) == null) return Fail(403);
            if (!ModelState.IsValid || q?.Length > 100) return Fail(400);
            var group = key == "menus" && type == 99 ? "parent-menu" : TargetGroup(key, type);
            if (group == null) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                IEnumerable<ToolTarget> items;
                if (group == "type") items = ToolContentTypes().Where(x => (!id.HasValue || x.Id == id) &&
                    (string.IsNullOrEmpty(q) || x.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).Take(40).ToList();
                else
                {
                    var query = ToolTargetsQuery(uow, group);
                    if (query == null) items = new ToolTarget[0];
                    else
                    {
                        if (id.HasValue) query = query.Where(x => x.Id == id);
                        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Title.Contains(q));
                        items = query.OrderByDescending(x => x.Id).Take(40).ToList();
                    }
                }
                return Json(new { items }, JsonRequestBehavior.AllowGet);
            }
        }

        private sealed class SlideInput
        {
            public Guid Id { get; set; }
            public string Title { get; set; }
            public string Link { get; set; }
        }

        public sealed class ToolInput
        {
            public string Key { get; set; }
            public string Operation { get; set; }
            public int Id { get; set; }
            public int? Parent { get; set; }
            public string Title { get; set; }
            public string Link { get; set; }
            public string Icon { get; set; }
            public short? Language { get; set; }
            public short? Place { get; set; }
            public int? Type { get; set; }
            public string Target { get; set; }
            public int? Sort { get; set; }
            public bool Active { get; set; }
            public Guid? Cover { get; set; }
            public Guid? HomeCover { get; set; }
            public Guid? Video { get; set; }
            public string Aparat { get; set; }
            public int? Duration { get; set; }
            public string Caption { get; set; }
            public string ButtonTitle { get; set; }
            public string ButtonUrl { get; set; }
            public string Start { get; set; }
            public string End { get; set; }
            public string Timer { get; set; }
            public int? Position { get; set; }
            public int? TimerWidth { get; set; }
            public string Color { get; set; }
            [AllowHtml] public string Message { get; set; }
            public bool Rich { get; set; }
            public int Repeat { get; set; }
            public string Images { get; set; }
            public int? Before { get; set; }
            public int? NewParent { get; set; }
        }

        private static bool SafeToolLink(string link)
        {
            if (string.IsNullOrWhiteSpace(link)) return true;
            if (link.Any(char.IsControl) || link.Contains("\\")) return false;
            if (link.StartsWith("#")) return true;
            if (link.StartsWith("/")) return !link.StartsWith("//");
            return Uri.TryCreate(link, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http");
        }

        private static DateTime? ToolDate(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            return DateTime.ParseExact(text, "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
        }

        private static bool ValidPopup(string text, int limit = 24000)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > limit) return false;
            try
            {
                using (var reader = XmlReader.Create(new System.IO.StringReader("<root>" + text + "</root>"),
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit + 32 }))
                {
                    var doc = XDocument.Load(reader);
                    const string tags = "|p|div|span|br|hr|strong|b|em|i|u|s|code|ul|ol|li|a|img|video|audio|h1|h2|h3|h4|blockquote|table|tbody|thead|tfoot|tr|th|td|colgroup|col|iframe|";
                    return !doc.DescendantNodes().Any(n => n is XCData || n is XComment || n is XProcessingInstruction) && doc.Root.Descendants().All(x =>
                        x.Name.NamespaceName == "" && tags.Contains("|" + x.Name.LocalName + "|") &&
                        (x.Name != "iframe" || Regex.IsMatch((string)x.Attribute("src") ?? "",
                            @"\Ahttps://(?:www\.aparat\.com/video/video/embed/videohash/[A-Za-z0-9]{1,64}/vt/frame|www\.youtube-nocookie\.com/embed/[A-Za-z0-9_-]{11})\z")) &&
                        x.Attributes().All(a => a.Name.NamespaceName == "" &&
                            ((x.Name == "a" && a.Name == "href" ||
                              (x.Name == "img" || x.Name == "video" || x.Name == "audio") && a.Name == "src") && SafeToolLink(a.Value)
                             || a.Name == "title" || x.Name == "img" && a.Name == "alt" ||
                             (x.Name == "video" || x.Name == "audio") &&
                                 (a.Name == "controls" && (a.Value == "" || a.Value == "controls") || a.Name == "preload" && a.Value == "none") ||
                             (x.Name == "p" || x.Name == "h1" || x.Name == "h2" || x.Name == "h3" || x.Name == "h4") &&
                                 a.Name == "style" && Regex.IsMatch(a.Value, @"\Atext-align:\s*(left|right|center|justify);?\z") ||
                             x.Name == "ol" && a.Name == "start" && Regex.IsMatch(a.Value, @"\A[0-9]{1,6}\z") ||
                             x.Name == "iframe" && (a.Name == "src" || a.Name == "allowfullscreen" && a.Value == "true" || a.Name == "loading" && a.Value == "lazy") ||
                             x.Name == "a" && (a.Name == "target" && a.Value == "_blank" || a.Name == "rel" && a.Value == "noopener") ||
                             (x.Name == "table" || x.Name == "col") && a.Name == "style" &&
                                 Regex.IsMatch(a.Value, @"\A(?:min-)?width:\s*[0-9]{1,4}px;?\z") ||
                             (x.Name == "td" || x.Name == "th") &&
                                 (a.Name == "colspan" || a.Name == "rowspan") && Regex.IsMatch(a.Value, @"\A[1-9][0-9]?\z") ||
                             (a.Name == "width" || a.Name == "height") && Regex.IsMatch(a.Value, @"^\d{1,4}$") ||
                             a.Name == "dir" && (a.Value == "rtl" || a.Value == "ltr"))));
                }
            }
            catch (XmlException) { return false; }
        }

        private static string MediaName(UnitOfWorkClass uow, Guid? id, string kind)
        {
            if (!id.HasValue) return null;
            var name = uow.AttachmentRepository.GetByID(id.Value)?.FileName;
            if (string.IsNullOrEmpty(name)) throw new FormatException();
            var extension = System.IO.Path.GetExtension(name);
            if (kind == "image" && !Regex.IsMatch(extension, @"^\.(jpe?g|png|gif|webp|avif|bmp|ico)$", RegexOptions.IgnoreCase)
                || kind == "video" && !Regex.IsMatch(extension, @"^\.(mp4|webm|mov|m4v|ogv)$", RegexOptions.IgnoreCase))
                throw new FormatException();
            return name;
        }

        private string MenuDestination(UnitOfWorkClass uow, ToolInput m, int? id, string file)
        {
            var tail = id.HasValue ? id.Value.ToString(CultureInfo.InvariantCulture) + "/" : "";
            Func<string,string> slug = s => Uri.EscapeDataString((s ?? "").Trim().Replace(" ", "-"));
            switch (m.Type)
            {
                case 1:
                case 11:
                    var content = uow.ContentRepository.GetByID(id);
                    var theme = ReadTheme(ContentTypesWritePath ?? Server.MapPath("~/Content/Xml/Theme.xml"));
                    var video = theme.Root.Element("ContentTypes").Elements("ContentType")
                        .Any(x => (int)x.Element("Id") == content.ContentTypeId && (bool?)x.Element("IsVideo") == true);
                    return content.IsSuperDeal ? "/SuperDeal" : (video ? "/TFMag/Video/" : "/TFMag/blog/") + tail + slug(content.PageAddress);
                case 2: return "/Content/UploadFiles/" + file;
                case 3:
                    var category = uow.context.Categories.Find(id);
                    return (category.IsVideo ? "/TFMag/videoCategory/" : "/TFMag/category/") + tail + slug(category.PageAddress);
                case 4: return "/tag/" + tail + slug(uow.context.Tags.Find(id).TagName);
                case 6: return uow.context.Socials.Find(id).Link;
                case 7:
                    var paths = new Dictionary<int, string> { [0]="/pages", [1]="/news", [2]="/mag", [3]="/TFMag/blog", [5]="/TFMag/videos", [7]="/TFMag/podcasts" };
                    return paths.TryGetValue(id.Value, out var path) ? path : "#";
                case 8:
                case 13:
                    var cat = uow.context.ProductCategories.Include(x => x.ProductType).Single(x => x.Id == id);
                    var child = cat.ParrentId.HasValue || m.Type == 13;
                    var prefix = new Dictionary<int,string> { [3]="File", [4]="Course", [5]="Tour" };
                    var route = prefix.TryGetValue(cat.ProductType.DataType, out var name) ? name + (child ? "Search" : "Category") : child ? "TFS" : "TFC";
                    return "/" + route + "/" + tail + slug(child ? cat.PageAddress2 ?? cat.PageAddress : cat.PageAddress);
                case 9: return "/Galleries";
                case 10:
                    var parent = m.Parent.HasValue ? uow.context.Menus.Find(m.Parent.Value) : null;
                    if (parent == null || (parent.TypeId != 8 && parent.TypeId != 13) || !parent.LinkId.HasValue ||
                        string.IsNullOrEmpty(parent.FinalLink) || !parent.FinalLink.StartsWith("/")) throw new FormatException();
                    return parent.FinalLink.TrimEnd('/') + "/List-" + id;
                case 12: return "/Page/" + m.Id + "/" + slug(m.Title);
                default: return m.Link ?? "#";
            }
        }

        private static SliderImageSetting SlideSetting(UnitOfWorkClass uow, SliderImage row)
        {
            return row.Setting ?? (row.Setting = uow.context.SliderImageSettings.Add(new SliderImageSetting { SliderImage = row }));
        }

        private static void ExistingTool<T>(IQueryable<T> scope, System.Data.Entity.DbSet<T> set, ToolInput m,
            Func<T,int> id, Action<T,int> sort, Action<T,bool> active) where T : class
        {
            var row = set.Find(m.Id);
            if (m.Operation == "toggle") { active(row, m.Active); return; }
            if (m.Operation == "delete") { set.Remove(row); return; }
            var ordered = scope.ToList();
            var index = ordered.FindIndex(x => id(x) == m.Id);
            if (index < 0) return;
            if (m.Operation == "reorder")
            {
                if (m.Before == m.Id) return;
                ordered.RemoveAt(index);
                var before = ordered.FindIndex(x => id(x) == m.Before);
                if (before < 0) throw new FormatException();
                ordered.Insert(before, row);
            }
            else
            {
                var next = index + (m.Operation == "up" ? -1 : 1);
                if (next < 0 || next >= ordered.Count) return;
                ordered[index] = ordered[next];
                ordered[next] = row;
            }
            for (var i = 0; i < ordered.Count; i++) sort(ordered[i], i + 1);
        }

        [HttpPost]
        public async Task<ActionResult> SaveTool(ToolInput m)
        {
            if (m == null || !ModelState.IsValid || m.Parent < 1 || m.NewParent < 0) return Fail(400);
            short access;
            switch (m.Operation)
            {
                case "create": access = 1; break;
                case "edit": case "toggle": case "up": case "down": case "reorder": access = 2; break;
                case "delete": access = 3; break;
                default: return Fail(400);
            }
            var actor = await ToolStaff(m.Key, access);
            if (actor == null) return Fail(403);
            try
            {
                using (var uow = new UnitOfWorkClass())
                {
                    var db = uow.context;
                    using (var transaction = db.Database.BeginTransaction())
                    {
                        var creating = m.Operation == "create";
                        var editing = m.Operation == "edit" || creating;
                        var parentMenu = m.Key == "menus" && m.Parent.HasValue ? db.Menus.Find(m.Parent.Value) : null;
                        if ((m.Key == "menus" && m.Parent.HasValue && parentMenu == null) ||
                            (m.Key == "slides" && (!m.Parent.HasValue || db.Sliders.Find(m.Parent.Value) == null))) return Fail(404);
                        var scope = ToolRows(uow, m.Key, m.Parent);
                        var old = creating ? null : scope.SingleOrDefault(x => x.Id == m.Id);
                        if (!creating && old == null) return Fail(404);
                        if (!editing)
                        {
                            if (m.Operation == "delete" && m.Key == "menus" && old.Children != 0) return Fail(409);
                            switch (m.Key)
                            {
                                case "socials": ExistingTool(db.Socials.OrderBy(x => x.DisplaySort).ThenBy(x => x.Id), db.Socials, m, x => x.Id, (x,n) => x.DisplaySort=n, (x,b) => x.IsActive=b); break;
                                case "menus": ExistingTool(db.Menus.Where(x => x.MenuID == m.Parent).OrderBy(x => x.DisplaySort).ThenBy(x => x.Id), db.Menus, m, x => x.Id, (x,n) => x.DisplaySort=n, (x,b) => x.IsActive=b); break;
                                case "sliders": ExistingTool(db.Sliders.OrderBy(x => x.DisplaySort).ThenBy(x => x.Id), db.Sliders, m, x => x.Id, (x,n) => x.DisplaySort=n, (x,b) => x.IsActive=b); break;
                                case "slides": ExistingTool(db.SliderImages.Include(x => x.Setting).Where(x => x.SliderId == m.Parent).OrderBy(x => x.DisplaySort).ThenBy(x => x.Id), db.SliderImages, m, x => x.Id, (x,n) => x.DisplaySort=n, (x,b) => { db.Entry(x).Reference(y => y.Setting).Load(); SlideSetting(uow,x).IsActive=b; }); break;
                                case "tfshow": ExistingTool(db.TfShowVideos.OrderBy(x => x.DisplaySort).ThenBy(x => x.Id), db.TfShowVideos, m, x => x.Id, (x,n) => x.DisplaySort=n, (x,b) => x.IsActive=b); break;
                                case "popups":
                                    var popup = db.PopUps.Find(m.Id);
                                    if (m.Operation == "delete") db.PopUps.Remove(popup);
                                    else if (m.Operation == "toggle") popup.IsActive = m.Active;
                                    else return Fail(400);
                                    break;
                            }
                        }
                        else
                        {
                            m.Title = (m.Title ?? "").Trim();
                            if ((m.Key != "slides" && m.Title.Length == 0) || m.Title.Length > (m.Key == "tfshow" ? 150 : 100) ||
                                m.Icon?.Length > 100 || m.Link?.Length > 2000 || m.ButtonUrl?.Length > 2048 || m.Sort < 0 ||
                                !SafeToolLink(m.Link) || !SafeToolLink(m.ButtonUrl)) return Fail(400);
                            var cover = MediaName(uow, m.Cover, "image");
                            MediaName(uow, m.HomeCover, "image");
                            MediaName(uow, m.Video, "video");
                            var sort = m.Sort ?? old?.Sort ?? ((scope.Max(x => (int?)x.Sort) ?? 0) + 1);
                            var start = ToolDate(m.Start);
                            var end = ToolDate(m.End);
                            if (start > end) return Fail(400);
                            int? target = null;
                            Guid? targetFile = null;
                            string targetName = null;
                            if (m.Type.HasValue)
                            {
                                var group = TargetGroup(m.Key, m.Type.Value);
                                if (group == null) return Fail(400);
                                if (group == "file")
                                {
                                    targetFile = Guid.Parse(m.Target);
                                    targetName = MediaName(uow, targetFile, null);
                                }
                                else if (group != "none" && !string.IsNullOrWhiteSpace(m.Target))
                                {
                                    target = int.Parse(m.Target, CultureInfo.InvariantCulture);
                                    if (group == "type" ? !ToolContentTypes().Any(x => x.Id == target)
                                        : !(ToolTargetsQuery(uow, group)?.Any(x => x.Id == target) ?? false)) return Fail(400);
                                }
                                else if (group != "none" && m.Key == "menus") return Fail(400);
                            }
                            switch (m.Key)
                            {
                                case "socials":
                                    if (string.IsNullOrWhiteSpace(m.Link)) return Fail(400);
                                    var social = creating ? db.Socials.Add(new Social()) : db.Socials.Find(m.Id);
                                    social.Title=m.Title; social.Link=m.Link; social.Icon=m.Icon; social.Cover=m.Cover;
                                    social.LanguageId=m.Language; social.DisplaySort=sort; social.IsActive=m.Active;
                                    break;
                                case "menus":
                                    var nextParentId = m.NewParent.HasValue ? (m.NewParent == 0 ? null : m.NewParent) : m.Parent;
                                    var nextParent = nextParentId.HasValue ? db.Menus.Find(nextParentId.Value) : null;
                                    if (nextParentId.HasValue && nextParent == null) return Fail(400);
                                    var ancestors = new HashSet<int>();
                                    for (var node = nextParent; node != null; node = node.MenuID.HasValue ? db.Menus.Find(node.MenuID.Value) : null)
                                        if (node.Id == m.Id || !ancestors.Add(node.Id)) return Fail(409);
                                    var place = nextParent?.PlaceShow ?? m.Place ?? (short?)old?.Place ?? 1;
                                    if (place < 1 || place > 12) return Fail(400);
                                    var menu = creating ? db.Menus.Add(new Menu { MenuID=m.Parent }) : db.Menus.Find(m.Id);
                                    menu.MenuID=nextParentId;
                                    m.Parent=nextParentId;
                                    menu.Title=m.Title; menu.OffLink=m.Link; menu.TypeId=m.Type; menu.LinkId=target; menu.LinkUniqIdentifier=targetFile;
                                    menu.icon=m.Icon; menu.Cover=m.Cover; menu.HomeCover=m.HomeCover; menu.PlaceShow=place;
                                    menu.LanguageId=nextParent?.LanguageId ?? m.Language ?? (short?)old?.Language; menu.DisplaySort=sort; menu.IsActive=m.Active;
                                    if (creating && m.Type == 12) { db.SaveChanges(); m.Id = menu.Id; }
                                    var final = MenuDestination(uow,m,target,targetName);
                                    if (!SafeToolLink(final)) return Fail(400);
                                    menu.FinalLink=final;
                                    break;
                                case "sliders":
                                    if (!m.Type.HasValue || !m.Language.HasValue) return Fail(400);
                                    var slider = creating ? db.Sliders.Add(new Slider()) : db.Sliders.Find(m.Id);
                                    slider.Title=m.Title; slider.TypeId=m.Type.Value; slider.LinkId=target ?? 0;
                                    slider.DisplaySort=sort; slider.LanguageId=m.Language; slider.IsActive=m.Active;
                                    if (!string.IsNullOrWhiteSpace(m.Images))
                                    {
                                        var images=Newtonsoft.Json.JsonConvert.DeserializeObject<List<SlideInput>>(m.Images);
                                        if (images == null || images.Count > 30 || images.Any(x => x == null || x.Title?.Length > 100 || x.Link?.Length > 2000 || !SafeToolLink(x.Link)) ||
                                            images.Select(x => x.Id).Distinct().Count() != images.Count) return Fail(400);
                                        var imageSort=creating ? 0 : db.SliderImages.Where(x => x.SliderId == m.Id).Max(x => (int?)x.DisplaySort) ?? 0;
                                        foreach (var image in images)
                                        {
                                            MediaName(uow,image.Id,"image");
                                            db.SliderImages.Add(new SliderImage { Slider=slider, Cover=image.Id, Title=image.Title, Link=image.Link, DisplaySort=++imageSort });
                                        }
                                    }
                                    break;
                                case "slides":
                                    if (!m.Cover.HasValue || m.Position < 0 || m.Position > 8 || m.TimerWidth < 0 || m.TimerWidth > 3 ||
                                        !string.IsNullOrEmpty(m.Color) && !Regex.IsMatch(m.Color,@"^#[0-9a-fA-F]{6}$")) return Fail(400);
                                    var slide=creating ? db.SliderImages.Add(new SliderImage { SliderId=m.Parent.Value }) : db.SliderImages.Include(x => x.Setting).Single(x => x.Id == m.Id);
                                    slide.Title=m.Title; slide.Link=m.Link; slide.Cover=m.Cover.Value; slide.DisplaySort=sort; slide.ExpireDate=ToolDate(m.Timer);
                                    slide.SliderTimerPosition=(SliderTimerPosition?)m.Position; slide.SliderTimerWidth=(SliderTimerWidth?)m.TimerWidth; slide.color=m.Color;
                                    var settings=SlideSetting(uow,slide);
                                    settings.StartAt=start; settings.EndAt=end; settings.IsActive=m.Active; settings.VideoId=m.Video;
                                    break;
                                case "tfshow":
                                    if (m.Caption?.Length > 2000 || m.ButtonTitle?.Length > 100 || m.Duration <= 0 ||
                                        !string.IsNullOrWhiteSpace(m.ButtonTitle) && string.IsNullOrWhiteSpace(m.ButtonUrl)) return Fail(400);
                                    var hash = (m.Aparat ?? "").Trim();
                                    string poster = null;
                                    var duration = m.Duration;
                                    if (hash.Length > 0)
                                    {
                                        if (hash.Length > 300 || m.Video.HasValue) return Fail(400);
                                        var match = Regex.Match(hash, @"^(?:https://(?:www\.)?aparat\.com/v/)?([A-Za-z0-9]{2,64})(?:[/?#].*)?$");
                                        if (!match.Success) return Fail(400);
                                        hash=match.Groups[1].Value;
                                        if (hash == old?.Aparat) { poster=old.Poster; duration=duration ?? old.Duration; }
                                        if (duration == null || poster == null)
                                        {
                                            try
                                            {
                                                var videoInfo=JObject.Parse(await AparatClient.GetStringAsync("https://www.aparat.com/etc/api/video/videohash/" + hash))["video"];
                                                duration=duration ?? (int?)videoInfo?["duration"];
                                                var candidate=(string)(videoInfo?["big_poster"] ?? videoInfo?["small_poster"]);
                                                if (candidate?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true && SafeToolLink(candidate)) poster=candidate;
                                            }
                                            catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is Newtonsoft.Json.JsonException || e is FormatException) { }
                                        }
                                        if (duration == null || duration <= 0) return Fail(422);
                                    }
                                    else if (!m.Video.HasValue) return Fail(400);
                                    var show=creating ? db.TfShowVideos.Add(new TfShowVideo { CreatedAt=DateTime.Now }) : db.TfShowVideos.Find(m.Id);
                                    show.Title=m.Title; show.Caption=m.Caption; show.CoverId=m.Cover; show.VideoId=m.Video; show.AparatHash=hash.Length == 0 ? null : hash;
                                    show.PosterUrl=poster; show.DurationSeconds=duration; show.ButtonTitle=m.ButtonTitle; show.ButtonUrl=m.ButtonUrl;
                                    show.DisplaySort=sort; show.IsActive=m.Active;
                                    break;
                                case "popups":
                                    if (!m.Type.HasValue || !m.Language.HasValue || m.Repeat < 0) return Fail(400);
                                    var message=m.Message;
                                    if (!m.Rich && cover != null)
                                    {
                                        message="<img src=\"/Content/UploadFiles/" + System.Web.HttpUtility.HtmlAttributeEncode(cover) + "\" />";
                                        if (!string.IsNullOrWhiteSpace(m.Link)) message="<a href=\"" + System.Web.HttpUtility.HtmlAttributeEncode(m.Link) + "\">" + message + "</a>";
                                    }
                                    if (!ValidPopup(message) && (string.IsNullOrWhiteSpace(message) || old?.Message != message)) return Fail(422);
                                    var popup=creating ? db.PopUps.Add(new PopUp { InsertDate=DateTime.Now }) : db.PopUps.Find(m.Id);
                                    popup.Title=m.Title; popup.PopUpType=m.Rich; popup.PopUpMessage=message; popup.TypeId=(PopUpPage)m.Type.Value;
                                    popup.LinkId=target; popup.LanguageId=m.Language.Value; popup.CountViewPerDay=m.Repeat;
                                    popup.StartDate=start; popup.ExpireDate=end; popup.IsActive=m.Active; popup.PopUpEditVersion++;
                                    break;
                            }
                        }
                        db.SaveChanges();
                        transaction.Commit();
                    }
                }
                TfShop.Infrastructure.EventLog.Logger.Add((short)(m.Operation == "create" ? 2 : m.Operation == "delete" ? 4 : 3),
                    "AdminTools", m.Key + "/" + m.Operation, true, 200,
                    "id=" + m.Id.ToString(CultureInfo.InvariantCulture), DateTime.Now, actor.Id);
                return Json(new { ok = true });
            }
            catch (Newtonsoft.Json.JsonException) { return Fail(400); }
            catch (FormatException) { return Fail(400); }
            catch (ArgumentException) { return Fail(400); }
            catch (OverflowException) { return Fail(400); }
            catch (DbUpdateException) { return Fail(409); }
            catch (System.Data.Entity.Validation.DbEntityValidationException) { return Fail(422); }
        }
    }
}
