using System;
using System.Data.Entity;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Mvc;
using Domain;
using TfShop.Infrastructure.Security;
using UnitOfWork;

namespace TfShop.Controllers
{
    public sealed partial class AdminV1Controller
    {
        private static bool SmsOverviewRole(string role) => role == "Admin" || role == "Security" || role == "SuperUser";

        private static bool SmsAllowed(string id, System.Collections.Generic.IEnumerable<string> roles, string kind, short? access = null)
        {
            if (!access.HasValue && roles.Any(SmsOverviewRole) && new[] { "overview", "patterns", "campaigns", "offers", "availability", "cancellation", "survey" }.Contains(kind)) return true;
            if (kind == "groups")
                return roles.Any(r => r == "Admin" || r == "Security" || r == "SuperUser")
                    && ModulePermission.check(id, access.HasValue ? 1 : 9, access);
            int module = kind == "patterns" ? 22 : kind == "campaigns" || kind == "templates" || kind == "offers" || kind == "settings" ? 24 : 0;
            return module != 0 && roles.Any(CommentRoles.Contains) && ModulePermission.check(id, module, access);
        }

        private static object SmsTypeLabels(Type type) => Enum.GetValues(type).Cast<Enum>().ToDictionary(
            value => Convert.ToInt32(value), value => ((DisplayAttribute)Attribute.GetCustomAttribute(
                type.GetField(value.ToString()), typeof(DisplayAttribute)))?.GetName() ?? value.ToString().Replace('_', ' '));

        [HttpGet]
        public async Task<ActionResult> AdvertisingSms(string kind, string q = null, int page = 1, int? id = null)
        {
            Response.Cache.SetNoStore();
            var staff = await Staff();
            if (staff == null) return Fail(403);
            var roles = await Users.GetRolesAsync(staff.Id);
            if (!SmsAllowed(staff.Id, roles, kind)) return Fail(403);
            if (!ModelState.IsValid || page < 1 || page > 10000 || q?.Length > 120 || id < 1) return Fail(400);
            var canReadReports = roles.Any(CommentRoles.Contains) && ModulePermission.check(staff.Id, 24, null);
            if (id.HasValue && (kind == "offers" || kind == "campaigns") && !canReadReports) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                var skip = (page - 1) * 25;
                q = (q ?? "").Trim();
                object[] items;
                switch (kind)
                {
                    case "settings":
                        var setting = db.Settings.AsNoTracking().Where(x => x.LanguageId == 1)
                            .Select(x => new { x.SMSHourStart, x.SMSHourEnd }).SingleOrDefault();
                        if (setting == null) return Fail(404);
                        return Json(new { setting, canEdit = SmsAllowed(staff.Id, roles, kind, 2) }, JsonRequestBehavior.AllowGet);
                    case "overview":
                        var now = DateTime.Now;
                        var offerStates = db.UserOfferMessageMembers.AsNoTracking().Where(x =>
                            x.UserOfferMessage.Offer.IsActive && x.UserOfferMessage.Offer.state &&
                            (!x.UserOfferMessage.Offer.ExpireDate.HasValue || x.UserOfferMessage.Offer.ExpireDate >= now) &&
                            (!x.UserOfferMessage.Offer.StartDate.HasValue || x.UserOfferMessage.Offer.StartDate <= now))
                            .Select(x => x.state);
                        var counts = offerStates.Concat(db.UserGroupMessageMembers.AsNoTracking().Select(x => x.state))
                            .GroupBy(x => x).Select(g => new { State = g.Key, Count = g.Count() }).ToList();
                        var total = counts.Sum(x => x.Count);
                        var waiting = counts.Where(x => x.State == OfferMessageSendMessageType.Waiting).Sum(x => x.Count);
                        var sent = counts.Where(x => x.State == OfferMessageSendMessageType.Sent).Sum(x => x.Count);
                        return Json(new { total, sent, waiting, failed = total - sent - waiting,
                            progress = total == 0 ? 0 : (total - waiting) * 100.0 / total }, JsonRequestBehavior.AllowGet);
                    case "availability":
                        items = db.letmeKnowMessages.AsNoTracking().Where(x => q == "" || x.Text.Contains(q)).OrderByDescending(x => x.Id)
                            .Skip(skip).Take(26).Select(x => new { x.Id, x.Text, x.InsertDate, Sent = x.state, Type = (int)x.LemeKnowTypeMessage }).ToArray();
                        break;
                    case "cancellation":
                        items = db.CancelOrderMenssage.AsNoTracking().Where(x => q == "" || x.Text.Contains(q)).OrderByDescending(x => x.Id)
                            .Skip(skip).Take(26).Select(x => new { x.Id, x.Text, x.InsertDate, Active = x.state, Type = (int)x.CancelOrderMenssageType }).ToArray();
                        break;
                    case "survey":
                        var delivery = db.SmsPatterns.AsNoTracking().Where(x => x.smsPatternType == SmsPatternType.تحویل_سفارش_درخواست_نظرسنجی_سفارش && (q == "" || x.Text.Contains(q)))
                            .Select(x => new { x.Id, x.Text, x.InsertDate, Active = x.state, IsDelivery = true });
                        var reminders = db.OrderReminderMenssage.AsNoTracking().Where(x => q == "" || x.Text.Contains(q))
                            .Select(x => new { x.Id, x.Text, x.InsertDate, Active = x.state, IsDelivery = false });
                        items = delivery.Concat(reminders).OrderByDescending(x => x.IsDelivery).ThenByDescending(x => x.Id).Skip(skip).Take(26).ToArray();
                        break;
                    case "patterns":
                        items = db.SmsPatterns.AsNoTracking().Where(x => x.smsPatternType != SmsPatternType.تحویل_سفارش_درخواست_نظرسنجی_سفارش && (q == "" || x.Text.Contains(q))).OrderBy(x => x.smsPatternType).ThenBy(x => x.Id)
                            .Skip(skip).Take(26).Select(x => new { x.Id, x.Text, x.InsertDate, Active = x.state, Type = (int)x.smsPatternType }).ToArray();
                        break;
                    case "templates":
                        items = db.TemplateSMS.AsNoTracking().Where(x => q == "" || x.Title.Contains(q) || x.Text.Contains(q)).OrderByDescending(x => x.Id)
                            .Skip(skip).Take(26).Select(x => new { x.Id, x.Title, x.Text, x.InsertDate }).ToArray();
                        break;
                    case "groups":
                        items = db.UserGroups.AsNoTracking().Where(x => q == "" || x.Name.Contains(q) || x.Descr.Contains(q)).OrderBy(x => x.DisplayOrder).ThenBy(x => x.Id)
                            .Skip(skip).Take(26).Select(x => new { x.Id, Title = x.Name, Text = x.Descr, x.InsertDate, x.DisplayOrder, Count = x.UserGroupSelects.Count() }).ToArray();
                        break;
                    case "campaigns":
                        if (id.HasValue)
                            items = db.UserGroupMessageMembers.AsNoTracking().Where(x => x.UserGroupMessageId == id)
                                .OrderBy(x => x.Id).Skip(skip).Take(26).Select(x => new { x.Id, Title = x.User.UserName, x.InsertDate, Type = (int)x.state }).ToArray();
                        else
                            items = db.UserGroupMessages.AsNoTracking().Where(x => q == "" || x.Text.Contains(q)).OrderByDescending(x => x.Id)
                                .Skip(skip).Take(26).Select(x => new { x.Id, x.Text, x.InsertDate, x.StartDate, Type = (int)x.OfferMessageType, Active = x.IsActive, Sent = x.state, Count = x.UserGroupMessageMembers.Count() }).ToArray();
                        break;
                    case "offers":
                        if (id.HasValue)
                            items = db.UserOfferMessageMembers.AsNoTracking().Where(x => x.UserOfferMessageId == id)
                                .OrderBy(x => x.Id).Skip(skip).Take(26).Select(x => new { x.Id, Title = x.User.UserName, x.InsertDate, Type = (int)x.state }).ToArray();
                        else
                            items = db.UserOfferMessages.AsNoTracking().Where(x => q == "" || x.Text.Contains(q)).OrderByDescending(x => x.Offer.IsActive).ThenByDescending(x => x.Id)
                                .Skip(skip).Take(26).Select(x => new { x.Id, x.OfferId, x.Text, x.InsertDate, x.StartDate, Type = (int)x.OfferMessageType, Active = x.IsActive, Sent = x.state, Count = x.UserOfferMessageMembers.Count() }).ToArray();
                        break;
                    default: return Fail(400);
                }
                var type = kind == "patterns" ? typeof(SmsPatternType) : kind == "availability" ? typeof(LemeKnowTypeMessage)
                    : kind == "cancellation" ? typeof(CancelOrderMenssageType)
                    : kind == "offers" || kind == "campaigns" ? (id.HasValue ? typeof(OfferMessageSendMessageType) : typeof(OfferMessageType)) : null;
                return Json(new { items = items.Take(25), hasNext = items.Length > 25, canReadReports,
                    typeLabels = type == null ? null : SmsTypeLabels(type),
                    canEdit = (kind == "patterns" || kind == "templates" || kind == "groups") && SmsAllowed(staff.Id, roles, kind, 2),
                    canEditDelivery = kind == "survey" && SmsAllowed(staff.Id, roles, "patterns", 2),
                    canCreate = (kind == "templates" || kind == "groups") && SmsAllowed(staff.Id, roles, kind, 1),
                    canDelete = kind == "templates" && SmsAllowed(staff.Id, roles, kind, 3) }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveAdvertisingSms(string kind, string operation, int? id, string title, string text, bool active = false, int displayOrder = 0, int? startHour = null, int? endHour = null)
        {
            var staff = await Staff();
            if (staff == null) return Fail(403);
            short access = operation == "create" ? (short)1 : operation == "edit" ? (short)2 : operation == "delete" ? (short)3 : (short)0;
            if (access == 0 || !ModelState.IsValid || (access == 1 ? id.HasValue : !id.HasValue || id < 1)) return Fail(400);
            if (!SmsAllowed(staff.Id, await Users.GetRolesAsync(staff.Id), kind, access)) return Fail(403);
            title = (title ?? "").Trim();
            text = (text ?? "").Trim();
            if (title.Length > 100 || text.Length > 2000 || displayOrder < 0) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                if (kind == "settings" && access == 2)
                {
                    if (id != 1 || !startHour.HasValue || !endHour.HasValue || startHour < 0 || startHour > 23 || endHour < 0 || endHour > 23) return Fail(400);
                    var setting = db.Settings.SingleOrDefault(x => x.LanguageId == 1);
                    if (setting == null) return Fail(404);
                    setting.SMSHourStart = startHour.Value;
                    setting.SMSHourEnd = endHour.Value;
                }
                else if (kind == "patterns" && access == 2 && text.Length > 0)
                {
                    var item = db.SmsPatterns.Find(id.Value);
                    if (item == null) return Fail(404);
                    item.Text = text;
                    item.state = active;
                }
                else if (kind == "templates")
                {
                    var item = access == 1 ? new TemplateSMS { InsertDate = DateTime.Now } : db.TemplateSMS.Find(id.Value);
                    if (item == null) return Fail(404);
                    if (access == 3) db.TemplateSMS.Remove(item);
                    else
                    {
                        if (title.Length == 0 || text.Length == 0) return Fail(400);
                        item.Title = title;
                        item.Text = text;
                        if (access == 1) db.TemplateSMS.Add(item);
                    }
                }
                else if (kind == "groups" && access != 3 && title.Length > 0)
                {
                    var item = access == 1 ? new UserGroup { InsertDate = DateTime.Now } : db.UserGroups.Find(id.Value);
                    if (item == null) return Fail(404);
                    item.Name = title;
                    item.Descr = text;
                    item.DisplayOrder = displayOrder;
                    item.UpdateDate = DateTime.Now;
                    if (access == 1) db.UserGroups.Add(item);
                }
                else return Fail(400);
                await db.SaveChangesAsync();
                return Json(new { ok = true });
            }
        }
    }
}
