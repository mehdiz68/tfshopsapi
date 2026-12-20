using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Mvc;
using Domain;
using Microsoft.AspNet.Identity;
using Microsoft.AspNet.Identity.EntityFramework;
using TfShop.Infrastructure.Security;
using UnitOfWork;

namespace TfShop.Controllers
{
    public sealed partial class AdminV1Controller
    {
        private static readonly string[] UserAdminRoles = { "Admin", "Security", "SuperUser", "Designer" };
        private static readonly string[] AssignableRoles = { "User", "Comment", "Support", "Designer", "Security", "Admin" };
        private static readonly string[] PublicUserRoles = { "User", "Comment" };
        private const int UserPageSize = 25;

        private async Task<ApplicationUser> UserAdmin(short? access = null, int module = 9)
        {
            var actor = await Staff();
            return actor != null && (await Users.GetRolesAsync(actor.Id)).Any(UserAdminRoles.Contains)
                && ModulePermission.check(actor.Id, module, access) ? actor : null;
        }

        private static bool CanChangeUser(string actorId, bool superUser, string id, IEnumerable<string> roles)
        {
            return id != actorId && !roles.Any(x => x == "Owner" || x == "SuperUser")
                && (superUser || roles.All(PublicUserRoles.Contains));
        }

        private ActionResult UserPage<T>(IQueryable<T> query, int page)
        {
            var rows = query.Skip((page - 1) * UserPageSize).Take(UserPageSize + 1).ToList();
            return Json(new { items = rows.Take(UserPageSize), page, hasNext = page < 10000 && rows.Count > UserPageSize },
                JsonRequestBehavior.AllowGet);
        }

        private static bool UserDateRange(string from, string to, out DateTime start, out DateTime end)
        {
            start = DateTime.MinValue;
            end = DateTime.MaxValue;
            if (!string.IsNullOrEmpty(from) && !DateTime.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out start))
                return false;
            if (!string.IsNullOrEmpty(to) && (!DateTime.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out end)
                || end == DateTime.MaxValue.Date)) return false;
            if (start > end) return false;
            if (!string.IsNullOrEmpty(to)) end = end.AddDays(1);
            return true;
        }

        [HttpGet]
        public async Task<ActionResult> UserAccounts(int page = 1, string q = null, string role = null, bool? disabled = null,
            bool? phoneConfirmed = null, bool? emailConfirmed = null, bool? gender = null, string from = null, string to = null,
            string activeFrom = null, string activeTo = null, string sort = null, string username = null, string phone = null, string fullName = null)
        {
            Response.Cache.SetNoStore();
            var actor = await UserAdmin();
            if (actor == null) return Fail(403);
            if (!ModelState.IsValid || page < 1 || page > 10000 || new[] { q, role, sort, username, phone, fullName }.Any(x => x != null && x.Length > 120)
                || !UserDateRange(from, to, out var start, out var end) || !UserDateRange(activeFrom, activeTo, out var activeStart, out var activeEnd))
                return Fail(400);
            var super = await Users.IsInRoleAsync(actor.Id, "SuperUser");
            var canEdit = ModulePermission.check(actor.Id, 9, 2);
            using (var uow = new UnitOfWorkClass())
            {
                var roles = uow.context.Roles.AsNoTracking().Select(r => new { r.Id, r.Name }).ToList();
                var query = uow.UserRepository.GetQueryList().AsNoTracking();
                if (!string.IsNullOrWhiteSpace(q))
                    query = query.Where(x => x.UserName.Contains(q) || x.PhoneNumber.Contains(q) || x.Email.Contains(q)
                        || (x.FirstName + " " + x.LastName).Contains(q));
                if (!string.IsNullOrWhiteSpace(username)) query = query.Where(x => x.UserName.Contains(username));
                if (!string.IsNullOrWhiteSpace(phone)) query = query.Where(x => x.PhoneNumber.Contains(phone));
                if (!string.IsNullOrWhiteSpace(fullName)) query = query.Where(x => (x.FirstName + " " + x.LastName).Contains(fullName));
                if (!string.IsNullOrEmpty(role))
                {
                    var roleId = roles.FirstOrDefault(x => x.Name == role)?.Id;
                    if (roleId == null) return Fail(400);
                    query = query.Where(x => x.Roles.Any(r => r.RoleId == roleId));
                }
                if (disabled.HasValue) query = query.Where(x => x.Disable == disabled.Value);
                if (phoneConfirmed.HasValue) query = query.Where(x => x.PhoneNumberConfirmed == phoneConfirmed.Value);
                if (emailConfirmed.HasValue) query = query.Where(x => x.EmailConfirmed == emailConfirmed.Value);
                if (gender.HasValue) query = query.Where(x => x.Gender == gender.Value);
                if (!string.IsNullOrEmpty(from)) query = query.Where(x => x.CreationDate >= start);
                if (!string.IsNullOrEmpty(to)) query = query.Where(x => x.CreationDate < end);
                if (!string.IsNullOrEmpty(activeFrom)) query = query.Where(x => x.LastActivityDate >= activeStart);
                if (!string.IsNullOrEmpty(activeTo)) query = query.Where(x => x.LastActivityDate < activeEnd);
                IOrderedQueryable<ApplicationUser> ordered;
                switch (sort)
                {
                    case "name": ordered = query.OrderBy(x => x.FirstName).ThenBy(x => x.LastName); break;
                    case "username": ordered = query.OrderBy(x => x.UserName); break;
                    case "activity": ordered = query.OrderByDescending(x => x.LastActivityDate); break;
                    case "oldest": ordered = query.OrderBy(x => x.CreationDate); break;
                    case "gender": ordered = query.OrderByDescending(x => x.Gender); break;
                    default: ordered = query.OrderByDescending(x => x.CreationDate); break;
                }
                var rows = ordered.ThenBy(x => x.Id).Skip((page - 1) * UserPageSize).Take(UserPageSize + 1)
                    .Select(x => new { x.Id, x.UserName, x.FirstName, x.LastName, x.Email, x.PhoneNumber,
                        x.Disable, x.EmailConfirmed, x.PhoneNumberConfirmed, x.Gender, x.CreationDate, x.LastActivityDate,
                        roleIds = x.Roles.Select(r => r.RoleId) }).ToList();
                var byId = roles.ToDictionary(x => x.Id, x => x.Name);
                return Json(new {
                    page, hasNext = page < 10000 && rows.Count > UserPageSize, roles = roles.Select(x => x.Name),
                    canCreate = ModulePermission.check(actor.Id, 9, 1),
                    items = rows.Take(UserPageSize).Select(x => {
                        var userRoles = x.roleIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
                        return new { id = x.Id, username = x.UserName, firstName = x.FirstName, lastName = x.LastName,
                            email = x.Email, phone = x.PhoneNumber, disabled = x.Disable, emailConfirmed = x.EmailConfirmed,
                            phoneConfirmed = x.PhoneNumberConfirmed, gender = x.Gender, created = LocalUserDate(x.CreationDate),
                            lastActivity = LocalUserDate(x.LastActivityDate), roles = userRoles,
                            canEdit = canEdit && CanChangeUser(actor.Id, super, x.Id, userRoles) };
                    })
                }, JsonRequestBehavior.AllowGet);
            }
        }

        private static string LocalUserDate(DateTime? date) => date?.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

        [HttpGet]
        public async Task<ActionResult> UserAccount(string id = null)
        {
            Response.Cache.SetNoStore();
            var actor = await UserAdmin();
            if (actor == null) return Fail(403);
            if (string.IsNullOrEmpty(id) && !ModulePermission.check(actor.Id, 9, 1)) return Fail(403);
            if (id?.Length > 128) return Fail(400);
            var super = await Users.IsInRoleAsync(actor.Id, "SuperUser");
            using (var uow = new UnitOfWorkClass())
            {
                var user = string.IsNullOrEmpty(id) ? null : uow.UserRepository.GetByID(id);
                if (!string.IsNullOrEmpty(id) && user == null) return Fail(404);
                var roles = user == null ? new List<string>() : (await Users.GetRolesAsync(id)).ToList();
                var canEdit = user != null && ModulePermission.check(actor.Id, 9, 2) && CanChangeUser(actor.Id, super, id, roles);
                var towns = uow.context.Cities.AsNoTracking().OrderBy(x => x.Name).Select(x => new { id = x.Id, provinceId = x.ProvinceId, name = x.Name }).ToList();
                var provinces = uow.context.Provinces.AsNoTracking().OrderBy(x => x.Name).Select(x => new { id = x.Id, name = x.Name }).ToList();
                var subscribed = user != null && !string.IsNullOrEmpty(user.Email) &&
                    uow.NewsLetterEmailRepository.GetQueryList().Any(x => x.Email == user.Email);
                var avatarFile = user?.Avatar == null ? null : uow.AttachmentRepository.GetQueryList()
                    .Where(x => x.Id == user.Avatar).Select(x => x.FileName).SingleOrDefault();
                var availableRoles = uow.context.Roles.AsNoTracking().Select(x => x.Name).ToList();
                return Json(new {
                    user = user == null ? null : new { id, username = user.UserName, phone = user.PhoneNumber, firstName = user.FirstName, lastName = user.LastName,
                        email = user.Email, gender = user.Gender, nationalCode = user.NationalCode, about = user.About, avatar = user.Avatar, avatarFile,
                        landline = user.LandlinePhone, postalCode = user.PostalCode, cityId = user.CityId,
                        address = user.Address, addressNumber = user.AddressNumber, addressUnit = user.AddressUnit,
                        cardNumber = canEdit ? user.CardNumber : null, accountNumber = canEdit ? user.AccountNumber : null, shaban = canEdit ? user.SHBNNumber : null,
                        disabled = user.Disable, emailConfirmed = user.EmailConfirmed, phoneConfirmed = user.PhoneNumberConfirmed,
                        blackList = user.BlackList, blacklistSms = user.SendSmsBlackList, blacklistMessage = user.MessageBlackList,
                        created = LocalUserDate(user.CreationDate), lastActivity = LocalUserDate(user.LastActivityDate), roles, subscribed },
                    provinces, cities = towns, canEdit,
                    canManagePermissions = canEdit && super && ModulePermission.check(actor.Id, 8, 2),
                    canViewOrders = ModulePermission.check(actor.Id, 25, null),
                    roles = (super ? AssignableRoles : PublicUserRoles).Where(availableRoles.Contains)
                }, JsonRequestBehavior.AllowGet);
            }
        }

        public sealed class UserAccountInput
        {
            public string Id { get; set; }
            public string Section { get; set; }
            [StringLength(50)] public string FirstName { get; set; }
            [StringLength(50)] public string LastName { get; set; }
            [StringLength(256)] public string Email { get; set; }
            [StringLength(15)] public string Phone { get; set; }
            [StringLength(512)] public string Password { get; set; }
            [StringLength(50)] public string Role { get; set; }
            [StringLength(10)] public string NationalCode { get; set; }
            [StringLength(2000)] public string About { get; set; }
            [StringLength(36)] public string Avatar { get; set; }
            public bool? Gender { get; set; }
            public bool Disabled { get; set; }
            public bool EmailConfirmed { get; set; }
            public bool PhoneConfirmed { get; set; }
            public bool Subscribed { get; set; }
            public bool BlackList { get; set; }
            public bool BlacklistSms { get; set; }
            [StringLength(1000)] public string BlacklistMessage { get; set; }
            public bool IncludeContact { get; set; }
            [StringLength(25)] public string Landline { get; set; }
            [StringLength(10)] public string PostalCode { get; set; }
            public int? CityId { get; set; }
            [StringLength(1000)] public string Address { get; set; }
            [StringLength(30)] public string AddressNumber { get; set; }
            [StringLength(30)] public string AddressUnit { get; set; }
            [StringLength(16)] public string CardNumber { get; set; }
            [StringLength(30)] public string AccountNumber { get; set; }
            [StringLength(26)] public string Shaban { get; set; }
        }

        [HttpPost]
        public async Task<ActionResult> SaveUserAccount(UserAccountInput input)
        {
            Response.Cache.SetNoStore();
            if (input == null || !ModelState.IsValid || input.Id?.Length > 128) return Fail(400);
            var creating = string.IsNullOrEmpty(input.Id);
            if (!creating && !new[] { "profile", "bank", "contact" }.Contains(input.Section)) return Fail(400);
            var actor = await UserAdmin(creating ? (short)1 : (short)2);
            if (actor == null) return Fail(403);
            var super = await Users.IsInRoleAsync(actor.Id, "SuperUser");
            if (creating && (string.IsNullOrEmpty(input.Phone) || !Regex.IsMatch(input.Phone, @"^09[0-9]{9}$")
                || string.IsNullOrWhiteSpace(input.Password) || !(await Users.PasswordValidator.ValidateAsync(input.Password)).Succeeded)) return Fail(400);
            try
            {
                using (var uow = new UnitOfWorkClass())
                using (var tx = uow.context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                {
                    var repository = uow.UserRepository;
                    var user = creating ? new ApplicationUser { UserName = input.Phone, PhoneNumber = input.Phone, CreationDate = DateTime.Now,
                        LockoutEnabled = true, SecurityStamp = Guid.NewGuid().ToString() } : repository.GetByID(input.Id);
                    if (user == null) return Fail(404);
                    var selectedRoleIds = user.Roles.Select(x => x.RoleId).ToList();
                    var currentRoles = uow.context.Roles.Where(x => selectedRoleIds.Contains(x.Id)).Select(x => x.Name).ToList();
                    if (!creating && !CanChangeUser(actor.Id, super, user.Id, currentRoles)) return Fail(403);
                    if (creating && repository.GetQueryList().Any(x => x.PhoneNumber == input.Phone || x.UserName == input.Phone)) return Fail(409);
                    if (creating) user.PasswordHash = Users.PasswordHasher.HashPassword(input.Password);
                    if (creating || input.Section == "profile")
                    {
                        input.Email = input.Email?.Trim();
                        input.NationalCode = input.NationalCode?.Trim();
                        if (string.IsNullOrWhiteSpace(input.FirstName) || string.IsNullOrWhiteSpace(input.LastName)
                            || (!string.IsNullOrEmpty(input.Email) && !new EmailAddressAttribute().IsValid(input.Email))
                            || (!string.IsNullOrEmpty(input.NationalCode) && !Regex.IsMatch(input.NationalCode, @"^[0-9]{10}$"))) return Fail(400);
                        var targetId = user.Id;
                        if ((!string.IsNullOrEmpty(input.Email) && repository.GetQueryList().Any(x => x.Email == input.Email && x.Id != targetId))
                            || (!string.IsNullOrEmpty(input.NationalCode) && repository.GetQueryList().Any(x => x.NationalCode == input.NationalCode && x.Id != targetId))) return Fail(409);
                        var oldEmail = user.Email;
                        user.FirstName = input.FirstName.Trim();
                        user.LastName = input.LastName.Trim();
                        user.Email = input.Email;
                        user.EmailConfirmed = !string.IsNullOrEmpty(input.Email) && input.EmailConfirmed;
                        if (!creating && user.PhoneNumberConfirmed != input.PhoneConfirmed)
                            uow.PhoneChangeLogRepository.Insert(new PhoneChangeLog { UserId = user.Id, OldValue = user.PhoneNumberConfirmed,
                                NewValue = input.PhoneConfirmed, ChangeDate = DateTime.Now });
                        user.PhoneNumberConfirmed = input.PhoneConfirmed;
                        user.NationalCode = input.NationalCode;
                        user.Gender = input.Gender;
                        user.About = input.About;
                        user.BlackList = input.BlackList;
                        user.MessageBlackList = input.BlacklistMessage;
                        user.SendSmsBlackList = input.BlacklistSms;
                        user.Disable = input.Disabled;
                        if (input.Avatar == "remove") user.Avatar = null;
                        else if (!string.IsNullOrEmpty(input.Avatar) && input.Avatar != "keep")
                        {
                            if (!ModulePermission.check(actor.Id, 1, null) || !Guid.TryParse(input.Avatar, out var avatarId)
                                || !uow.AttachmentRepository.GetQueryList().Any(x => x.Id == avatarId && x.IsActive
                                    && new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif" }.Contains(x.FileType.FileTypeName.ToLower())))
                                return Fail(400);
                            user.Avatar = avatarId;
                        }
                        var role = creating ? input.Role ?? "User" : input.Role;
                        if (!string.IsNullOrEmpty(role) && !(currentRoles.Count == 1 && currentRoles.Contains(role)))
                        {
                            if (!(super ? AssignableRoles : PublicUserRoles).Contains(role)) return Fail(403);
                            var roleId = uow.context.Roles.Where(x => x.Name == role).Select(x => x.Id).SingleOrDefault();
                            if (roleId == null) return Fail(400);
                            var permissions = uow.AdministratorPermissionRepository.GetQueryList().Where(x => x.UserId == targetId).ToList();
                            if (permissions.Count > 0) uow.AdministratorPermissionRepository.Delete(permissions);
                            var obsoleteRoles = user.Roles.Where(x => x.RoleId != roleId).ToList();
                            if (obsoleteRoles.Count > 0) uow.context.Set<IdentityUserRole>().RemoveRange(obsoleteRoles);
                            if (!selectedRoleIds.Contains(roleId)) user.Roles.Add(new IdentityUserRole { RoleId = roleId, UserId = targetId });
                        }
                        var mailing = uow.NewsLetterEmailRepository;
                        if (!string.IsNullOrEmpty(oldEmail) && (!input.Subscribed || oldEmail != user.Email || !user.EmailConfirmed))
                        {
                            var entries = mailing.GetQueryList().Where(x => x.Email == oldEmail && x.LanguageId == 1).ToList();
                            if (entries.Count > 0) mailing.Delete(entries);
                        }
                        if (input.Subscribed && user.EmailConfirmed && !mailing.GetQueryList().Any(x => x.Email == user.Email && x.LanguageId == 1))
                            mailing.Insert(new NewsLetterEmail { Email = user.Email, LanguageId = 1, InsertDate = DateTime.Now, IsVerified = true });
                    }
                    if (creating || input.Section == "bank")
                    {
                        if ((!string.IsNullOrEmpty(input.CardNumber) && !Regex.IsMatch(input.CardNumber, @"^[0-9]{16}$")) ||
                            (!string.IsNullOrEmpty(input.AccountNumber) && !Regex.IsMatch(input.AccountNumber, @"^[0-9]{1,30}$")) ||
                            (!string.IsNullOrEmpty(input.Shaban) && !Regex.IsMatch(input.Shaban, @"^IR[0-9]{24}$", RegexOptions.IgnoreCase))) return Fail(400);
                        user.CardNumber = input.CardNumber;
                        user.AccountNumber = input.AccountNumber;
                        user.SHBNNumber = input.Shaban?.ToUpperInvariant();
                    }
                    if (creating || input.Section == "contact" || (input.Section == "profile" && input.IncludeContact))
                    {
                        var addressChanged = creating || input.CityId != user.CityId || input.Address != user.Address ||
                            input.AddressNumber != user.AddressNumber || input.AddressUnit != user.AddressUnit;
                        var city = input.CityId.HasValue ? uow.context.Cities.Find(input.CityId.Value) : null;
                        if ((input.CityId.HasValue && city == null) || (addressChanged && !string.IsNullOrWhiteSpace(input.Address) &&
                            (city == null || string.IsNullOrWhiteSpace(input.AddressNumber) || string.IsNullOrWhiteSpace(input.AddressUnit)))) return Fail(400);
                        user.CityId = city?.Id;
                        if (city != null) { user.City = city.Name; user.State = city.ProvinceId; }
                        user.LandlinePhone = input.Landline;
                        user.PostalCode = input.PostalCode;
                        user.Address = input.Address;
                        user.AddressNumber = input.AddressNumber;
                        user.AddressUnit = input.AddressUnit;
                    }
                    if (creating) repository.Insert(user);
                    if (creating || input.Section == "profile") InvalidateUserSessions(user);
                    uow.Save();
                    tx.Commit();
                    AuditUser(actor.Id, user.Id, creating ? "create" : "edit-" + input.Section, creating ? (short)2 : (short)3);
                    return Json(new { id = user.Id });
                }
            }
            catch (DbUpdateException) { return Fail(409); }
            catch (System.Data.SqlClient.SqlException) { return Fail(409); }
        }

        private static void InvalidateUserSessions(ApplicationUser user)
        {
            user.SecurityStamp = Guid.NewGuid().ToString();
            user.JWTtoken = null;
            user.JWTtokenExpire = null;
            user.RefreshToken = null;
            user.RefreshTokenExpire = null;
        }

        private static void AuditUser(string actorId, string targetId, string operation, short kind = 3)
        {
            try {
                Infrastructure.EventLog.Logger.Add(kind, "UserManagement", operation, false, 200,
                    "user=" + targetId, DateTime.Now, actorId);
            } catch (Exception ex) { System.Diagnostics.Trace.TraceError("User audit unavailable: {0}", ex.GetType().Name); }
        }

        [HttpPost]
        public async Task<ActionResult> UserAccountAction(string id, string operation, string password = null)
        {
            Response.Cache.SetNoStore();
            if (string.IsNullOrEmpty(id) || id.Length > 128 || !new[] { "enable", "disable", "password" }.Contains(operation)) return Fail(400);
            var actor = await UserAdmin(2);
            if (actor == null) return Fail(403);
            var super = await Users.IsInRoleAsync(actor.Id, "SuperUser");
            if (operation == "password" && (string.IsNullOrWhiteSpace(password) || password.Length > 512
                || !(await Users.PasswordValidator.ValidateAsync(password)).Succeeded)) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var user = uow.UserRepository.GetByID(id);
                if (user == null) return Fail(404);
                if (!CanChangeUser(actor.Id, super, id, await Users.GetRolesAsync(id))) return Fail(403);
                if (operation == "password") user.PasswordHash = Users.PasswordHasher.HashPassword(password);
                else user.Disable = operation == "disable";
                InvalidateUserSessions(user);
                uow.Save();
            }
            AuditUser(actor.Id, id, operation);
            return Json(new { id });
        }

        [HttpGet]
        public async Task<ActionResult> UserAccountHistory(string id, string tab, int page = 1)
        {
            Response.Cache.SetNoStore();
            var actor = await UserAdmin();
            if (actor == null) return Fail(403);
            if (string.IsNullOrEmpty(id) || id.Length > 128 || page < 1 || page > 10000) return Fail(400);
            if ((tab == "orders" || tab == "gifts") && !ModulePermission.check(actor.Id, 25, null)) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                var profile = uow.UserRepository.GetQueryList().Where(x => x.Id == id).Select(x => new { x.UserName }).SingleOrDefault();
                if (profile == null) return Fail(404);
                switch (tab)
                {
                    case "addresses": return UserPage(db.UserAddresses.AsNoTracking().Where(x => x.UserId == id).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, title = x.Title, name = x.FullName, phone = x.PhoneNumber, landline = x.LandlinePhone,
                            postalCode = x.PostalCode, cityId = x.CityId, city = x.CityEntity.Name, province = x.CityEntity.Province.Name,
                            address = x.Address, number = x.AddressNumber, unit = x.AddressUnit,
                            longitude = x.FooterGoogleMapLongitude, latitude = x.FooterGoogleMapLatitude }), page);
                    case "orders": return UserPage(db.Orders.AsNoTracking().Where(x => x.UserId == id).OrderByDescending(x => x.InsertDate).ThenBy(x => x.Id)
                        .Select(x => new { id = x.Id, number = x.CustomerOrderId, bankNumber = x.BankOrderId, date = x.InsertDate, deleted = x.Isdelete, expired = x.IsExpire,
                            status = x.OrderStates.OrderByDescending(s => s.LogDate).ThenByDescending(s => s.Id).Select(s => (int?)s.state).FirstOrDefault(),
                            rows = x.OrderRows.Count(), payments = x.OrderWallets.Select(w => new { amount = w.Wallet.Price, type = w.Wallet.PaymentType }) }), page);
                    case "comments": return UserPage(db.ProductComments.AsNoTracking().Where(x => x.UserId == id).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, title = x.Title, product = x.Product.Title, productId = x.ProductId, text = x.Text,
                            active = x.IsActive, draft = x.IsTemp, purchased = x.IsBuy, useful = x.Useful, unuseful = x.Unuseful, date = x.InsertDate }), page);
                    case "questions": return UserPage(db.ProductQuestions.AsNoTracking().Where(x => x.UserId == id).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, product = x.Product.Title, productId = x.ProductId, text = x.Message, active = x.IsActive,
                            date = x.InsertDate, replies = x.ChildComment.OrderBy(y => y.Id).Take(20).Select(y => new { text = y.Message, date = y.InsertDate, admin = y.AdminAnswer }) }), page);
                    case "favorites": return UserPage(db.ProductFavorates.AsNoTracking().Where(x => x.UserId == id).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, product = x.Product.Title, productId = x.ProductId, folder = x.FolderName, text = x.Description, date = x.InsertDate }), page);
                    case "alerts": return UserPage(db.ProductLetmeknows.AsNoTracking().Where(x => x.UserId == id).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, product = x.Product.Title, productId = x.ProductId, variantId = x.ProductPriceId,
                            available = x.Available, amazing = x.AmazingOffer, notified = x.Notofied, sms = x.NotofiedSms,
                            email = x.NotofiedEmail, date = x.InsertDate, sent = x.SendDate }), page);
                    case "codes": return UserPage(db.UserCodeGifts.AsNoTracking().Where(x => x.UserId == id).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, code = x.Code, value = x.Value, type = x.CodeType, max = x.MaxValue, count = x.CountUse,
                            active = x.IsActive, expires = x.ExpireDate, usage = x.UserCodeGiftLogs.OrderByDescending(y => y.Id).Take(20)
                                .Select(y => new { value = y.Value, date = y.InsertDate, order = y.Order.CustomerOrderId }) }), page);
                    case "gifts": return UserPage(db.ProductGiftPackageOrders.AsNoTracking().Where(x => x.Order.UserId == id).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, title = x.ProductGiftPackage.Title, order = x.Order.CustomerOrderId, date = x.InsertDate,
                            smsSent = x.SmsSent, smsDate = x.SmsSentDate }), page);
                    case "attachments": return UserPage(uow.AttachmentRepository.GetQueryList().AsNoTracking().Where(x => x.UserId == id)
                        .OrderByDescending(x => x.InsertDate).ThenBy(x => x.Id)
                        .Select(x => new { id = x.Id, title = x.Title, file = x.FileName, size = x.Capacity, used = x.UseCount, active = x.IsActive,
                            date = x.InsertDate, folder = x.Folder.FolderName }), page);
                    case "activity": return UserPage(db.UserActivities.AsNoTracking().Where(x => x.LOGON_USER == profile.UserName).OrderByDescending(x => x.Id)
                        .Select(x => new { id = x.Id, date = x.LogDateTime, path = x.URL, referer = x.Referer, browser = x.Browser, platform = x.Platform }), page);
                    case "phone-history": return UserPage(uow.PhoneChangeLogRepository.GetQueryList().AsNoTracking().Where(x => x.UserId == id)
                        .OrderByDescending(x => x.Id).Select(x => new { id = x.Id, date = x.ChangeDate, previous = x.OldValue, current = x.NewValue }), page);
                    default: return Fail(400);
                }
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveUserAddress(string id, int addressId, string name, string phone, string landline,
            string postalCode, int cityId, string address, string number, string unit, string title)
        {
            Response.Cache.SetNoStore();
            var actor = await UserAdmin(2);
            if (actor == null) return Fail(403);
            if (string.IsNullOrEmpty(id) || id.Length > 128 || addressId <= 0 || cityId <= 0 ||
                new[] { name, phone, postalCode, address, number, unit }.Any(string.IsNullOrWhiteSpace)
                || name.Length > 100 || !Regex.IsMatch(phone, @"^09[0-9]{9}$") || !Regex.IsMatch(postalCode, @"^[0-9]{10}$")
                || address.Length > 500 || number.Length > 30 || unit.Length > 30 || landline?.Length > 25 || title?.Length > 100)
                return Fail(400);
            if (!CanChangeUser(actor.Id, await Users.IsInRoleAsync(actor.Id, "SuperUser"), id, await Users.GetRolesAsync(id))) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var row = uow.UserAddressRepository.GetQueryList().SingleOrDefault(x => x.Id == addressId && x.UserId == id);
                if (row == null) return Fail(404);
                if (!uow.context.Cities.Any(x => x.Id == cityId)) return Fail(400);
                row.FullName = name.Trim(); row.PhoneNumber = phone; row.LandlinePhone = landline; row.PostalCode = postalCode;
                row.CityId = cityId; row.Address = address.Trim(); row.AddressNumber = number.Trim(); row.AddressUnit = unit.Trim(); row.Title = title;
                uow.Save();
            }
            AuditUser(actor.Id, id, "edit-address");
            return Json(new { id });
        }

        [HttpPost]
        public async Task<ActionResult> SaveUserBenefit(string id, int recordId, string operation, long amount = 0, bool confirmed = false)
        {
            Response.Cache.SetNoStore();
            if (!ModelState.IsValid || string.IsNullOrEmpty(id) || id.Length > 128 || recordId <= 0 ||
                !confirmed || !new[] { "enable-code", "disable-code", "use-code", "resend-gift", "delete-gift" }.Contains(operation))
                return Fail(400);
            var actor = await UserAdmin(2);
            if (actor == null || !ModulePermission.check(actor.Id, 25, operation == "delete-gift" ? (short)3 : (short)2)) return Fail(403);
            var target = await Users.FindByIdAsync(id);
            if (target == null) return Fail(404);
            if (!CanChangeUser(actor.Id, await Users.IsInRoleAsync(actor.Id, "SuperUser"), id, await Users.GetRolesAsync(id))) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                if (operation.EndsWith("-code", StringComparison.Ordinal))
                {
                    using (var tx = uow.context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                    {
                        var code = uow.UserCodeGiftRepository.GetQueryList().Include("Offer").SingleOrDefault(x => x.Id == recordId && x.UserId == id);
                        if (code == null) return Fail(404);
                        if (operation == "use-code")
                        {
                            var now = DateTime.Now;
                            if (amount <= 0 || !code.IsActive || code.Offer.IsDeleted || !code.Offer.IsActive || !code.Offer.state
                                || (code.ExpireDate.HasValue && code.ExpireDate < now) || (code.Offer.ExpireDate.HasValue && code.Offer.ExpireDate < now)
                                || (code.Offer.StartDate.HasValue && code.Offer.StartDate > now)
                                || (code.MaxValue > 0 && amount > code.MaxValue) || (code.CodeType == 1 && amount > code.Value)
                                || (code.CountUse > 0 && uow.context.UserCodeGiftLogs.Count(x => x.UserCodeGiftId == code.Id && x.state) >= code.CountUse))
                                return Fail(409);
                            uow.context.UserCodeGiftLogs.Add(new UserCodeGiftLog { UserCodeGiftId = code.Id, UserId = id,
                                Value = amount, state = true, InsertDate = now });
                        }
                        else code.IsActive = operation == "enable-code";
                        uow.Save();
                        tx.Commit();
                    }
                }
                else
                {
                    var gift = uow.ProductGiftPackageOrderRepository.GetQueryList().Include("Order").Include("ProductGiftPackage")
                        .SingleOrDefault(x => x.Id == recordId && x.Order.UserId == id);
                    if (gift == null) return Fail(404);
                    if (operation == "delete-gift")
                    {
                        if (!uow.ProductGiftPackageOrderRepository.Delete(gift)) return Fail(409);
                    }
                    else
                    {
                        if (target.Disable || string.IsNullOrWhiteSpace(target.PhoneNumber)) return Fail(409);
                        var orderNumber = gift.Order.CustomerOrderId;
                        var message = Infrastructure.Sms.Pattern.GetSmsBody(SmsPatternType.ارسال_هدیه, id, orderNumber,
                            "https://www.tfshops.com/Profile/Detail/" + orderNumber, "https://www.tfshops.com/Profile/Rate/" + orderNumber,
                            "-", null, null, OrderStatus.آماده_ارسال.ToString().Replace('_', ' '), null, null, "-", "https://www.tfshops.com/Profile/Edit",
                            OrderGift: gift.ProductGiftPackage.Title);
                        if (string.IsNullOrWhiteSpace(message)) return Fail(409);
                        await new SmsService().SendSMSAsync(new IdentityMessage { Destination = target.PhoneNumber, Body = message }, Public: true, sendText: true);
                        gift.SmsSent = true;
                        gift.SmsSentDate = DateTime.Now;
                    }
                    uow.Save();
                }
            }
            AuditUser(actor.Id, id, operation);
            return Json(new { id });
        }

        [HttpGet]
        public async Task<ActionResult> UserAccountPermissions(string id)
        {
            Response.Cache.SetNoStore();
            var actor = await UserAdmin(2, 8);
            if (actor == null || !ModulePermission.check(actor.Id, 9, 2)) return Fail(403);
            if (string.IsNullOrEmpty(id) || id.Length > 128) return Fail(400);
            var target = await Users.FindByIdAsync(id);
            if (target == null) return Fail(404);
            var roles = await Users.GetRolesAsync(id);
            if (!await Users.IsInRoleAsync(actor.Id, "SuperUser") || !roles.Any(StaffRoles.Contains)
                || !CanChangeUser(actor.Id, true, id, roles)) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var items = uow.AdministratorModuleRepository.GetQueryList().AsNoTracking().OrderBy(x => x.Id)
                    .Select(x => new { id = x.Id, name = x.Name }).ToList();
                var permissionRows = uow.AdministratorPermissionRepository.GetQueryList().AsNoTracking()
                    .Where(x => x.UserId == id || x.UserId == actor.Id)
                    .Select(x => new { x.UserId, x.ModuleId, x.TypeAccess }).ToList();
                return Json(new { items = items.Select(x => new { x.id, x.name,
                    assigned = permissionRows.Where(p => p.UserId == id && p.ModuleId == x.id).Select(p => p.TypeAccess).Distinct(),
                    grantable = permissionRows.Where(p => p.UserId == actor.Id && p.ModuleId == x.id).Select(p => p.TypeAccess).Distinct()
                }) }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveUserPermissions(string id, string permissions)
        {
            Response.Cache.SetNoStore();
            var access = await UserAccountPermissions(id);
            if (!(access is JsonResult)) return access;
            var actor = await Staff();
            if (permissions?.Length > 8192) return Fail(400);
            var selected = (permissions ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            using (var uow = new UnitOfWorkClass())
            {
                var repository = uow.AdministratorPermissionRepository;
                var rows = repository.GetQueryList().Where(x => x.UserId == id || x.UserId == actor.Id).ToList();
                var grantable = rows.Where(x => x.UserId == actor.Id && x.TypeAccess >= 1 && x.TypeAccess <= 3)
                    .GroupBy(x => x.ModuleId + ":" + x.TypeAccess).ToDictionary(x => x.Key, x => x.First());
                if (selected.Any(x => !grantable.ContainsKey(x))) return Fail(403);
                var current = rows.Where(x => x.UserId == id).ToList();
                var removed = current.Where(x => grantable.ContainsKey(x.ModuleId + ":" + x.TypeAccess)
                    && !selected.Contains(x.ModuleId + ":" + x.TypeAccess)).ToList();
                if (removed.Count > 0) repository.Delete(removed);
                foreach (var key in selected.Where(key => !current.Any(x => key == x.ModuleId + ":" + x.TypeAccess)))
                {
                    var item = grantable[key];
                    repository.Insert(new AdministratorPermission { UserId = id, ModuleId = item.ModuleId, TypeAccess = item.TypeAccess });
                }
                uow.Save();
            }
            AuditUser(actor.Id, id, "permissions");
            return Json(new { id });
        }
    }
}
