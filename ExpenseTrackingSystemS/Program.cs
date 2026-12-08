using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using MongoDB.Bson;
using MongoDB.Driver;

namespace ExpenseTrackingSystem
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!Db.Load()) return;

            while (true)
            {
                using (LoginForm login = new LoginForm())
                {
                    if (login.ShowDialog() != DialogResult.OK) break;
                }
                bool logout;
                using (MainForm main = new MainForm())
                {
                    main.ShowDialog();
                    logout = main.LogoutRequested;
                }
                if (!logout) break;
            }
        }
    }

    static class Db
    {
        const string ConnectionString = "mongodb://localhost:27017";
        const string DatabaseName = "ExpenseTrackingDB";

        public static int CurrentUserId = -1;
        public static string CurrentName = "";

        static IMongoDatabase Database;
        static readonly FilterDefinitionBuilder<BsonDocument> Fb = Builders<BsonDocument>.Filter;

        static IMongoCollection<BsonDocument> Col(string name)
        {
            return Database.GetCollection<BsonDocument>(name);
        }

        public static bool Load()
        {
            try
            {
                MongoClientSettings settings = MongoClientSettings.FromConnectionString(ConnectionString);
                settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
                MongoClient client = new MongoClient(settings);
                Database = client.GetDatabase(DatabaseName);
                Database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Cannot connect to MongoDB at " + ConnectionString + ".\n\n" +
                    "Make sure MongoDB Server is installed and running.\n\n" + ex.Message,
                    "Expense Tracking System", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        static int NextId(string name)
        {
            FilterDefinition<BsonDocument> filter = Fb.Eq("_id", name);
            UpdateDefinition<BsonDocument> update = Builders<BsonDocument>.Update.Inc("Seq", 1);
            FindOneAndUpdateOptions<BsonDocument> options = new FindOneAndUpdateOptions<BsonDocument>();
            options.IsUpsert = true;
            options.ReturnDocument = ReturnDocument.After;
            BsonDocument doc = Col("Counters").FindOneAndUpdate(filter, update, options);
            return doc["Seq"].ToInt32();
        }

        static string Hash(string s)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "");
        }

        static BsonDateTime Day(DateTime d)
        {
            return new BsonDateTime(DateTime.SpecifyKind(d.Date, DateTimeKind.Local));
        }

        static FilterDefinition<BsonDocument> Mine()
        {
            return Fb.Eq("UserId", CurrentUserId);
        }

        public static readonly string[] SecurityQuestions = new string[]
        {
            "What was your first pet's name?",
            "What is your mother's maiden name?",
            "What city were you born in?",
            "What was your elementary school?",
            "What is your favorite food?"
        };

        static string NormalizeAnswer(string answer)
        {
            return (answer ?? "").Trim().ToLowerInvariant();
        }

        public static string Register(string fullName, string username, string password,
            string securityQuestion, string securityAnswer)
        {
            string lower = username.ToLowerInvariant();
            if (Col("Users").CountDocuments(Fb.Eq("UsernameLower", lower)) > 0)
                return "Username already exists.";

            int id = NextId("Users");
            BsonDocument user = new BsonDocument();
            user.Add("UserId", id);
            user.Add("Username", username);
            user.Add("UsernameLower", lower);
            user.Add("PasswordHash", Hash(password));
            user.Add("FullName", fullName);
            user.Add("SecurityQuestion", securityQuestion);
            user.Add("SecurityAnswerHash", Hash(NormalizeAnswer(securityAnswer)));
            Col("Users").InsertOne(user);

            AddCategory(id, "Food");
            AddCategory(id, "Transportation");
            AddCategory(id, "Electricity");
            AddCategory(id, "Internet");
            return null;
        }

        public static bool Login(string username, string password)
        {
            BsonDocument u = Col("Users")
                .Find(Fb.Eq("UsernameLower", username.ToLowerInvariant()))
                .FirstOrDefault();
            if (u == null) return false;
            if (u["PasswordHash"].AsString != Hash(password)) return false;
            CurrentUserId = u["UserId"].ToInt32();
            CurrentName = u["FullName"].AsString;
            return true;
        }

        public static void Logout()
        {
            CurrentUserId = -1;
            CurrentName = "";
        }

        public static string GetSecurityQuestion(string username)
        {
            BsonDocument u = Col("Users")
                .Find(Fb.Eq("UsernameLower", username.ToLowerInvariant()))
                .FirstOrDefault();
            if (u == null || !u.Contains("SecurityQuestion")) return null;
            return u["SecurityQuestion"].AsString;
        }

        public static string ResetPassword(string username, string answer, string newPassword)
        {
            FilterDefinition<BsonDocument> byUser = Fb.Eq("UsernameLower", username.ToLowerInvariant());
            BsonDocument u = Col("Users").Find(byUser).FirstOrDefault();
            if (u == null || !u.Contains("SecurityAnswerHash")) return "Account not found.";
            if (u["SecurityAnswerHash"].AsString != Hash(NormalizeAnswer(answer)))
                return "Incorrect answer to the security question.";
            Col("Users").UpdateOne(byUser,
                Builders<BsonDocument>.Update.Set("PasswordHash", Hash(newPassword)));
            return null;
        }

        static int AddCategory(int userId, string name)
        {
            int id = NextId("Categories");
            BsonDocument cat = new BsonDocument();
            cat.Add("CategoryId", id);
            cat.Add("UserId", userId);
            cat.Add("Name", name);
            Col("Categories").InsertOne(cat);
            return id;
        }

        static List<BsonDocument> MyCategories()
        {
            return Col("Categories").Find(Mine()).ToList();
        }

        static bool CategoryExists(string name, int exceptId)
        {
            foreach (BsonDocument d in MyCategories())
                if (d["CategoryId"].ToInt32() != exceptId
                    && string.Equals(d["Name"].AsString, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public static string AddCategory(string name)
        {
            if (CategoryExists(name, -1)) return "That category already exists.";
            AddCategory(CurrentUserId, name);
            return null;
        }

        public static string UpdateCategory(int id, string newName)
        {
            if (CategoryExists(newName, id)) return "That category already exists.";
            FilterDefinition<BsonDocument> byId = Fb.And(Mine(), Fb.Eq("CategoryId", id));
            BsonDocument row = Col("Categories").Find(byId).FirstOrDefault();
            if (row == null) return "Category not found.";
            string old = row["Name"].AsString;

            Col("Categories").UpdateOne(byId, Builders<BsonDocument>.Update.Set("Name", newName));
            Col("Transactions").UpdateMany(
                Fb.And(Mine(), Fb.Eq("Type", "Expense"), Fb.Eq("Category", old)),
                Builders<BsonDocument>.Update.Set("Category", newName));
            return null;
        }

        public static string DeleteCategory(int id)
        {
            if (Col("Expenses").CountDocuments(Fb.And(Mine(), Fb.Eq("CategoryId", id))) > 0)
                return "This category is used by existing expenses and cannot be deleted.";
            DeleteResult r = Col("Categories").DeleteOne(Fb.And(Mine(), Fb.Eq("CategoryId", id)));
            if (r.DeletedCount == 0) return "Category not found.";
            return null;
        }

        public static int EnsureCategory(string name)
        {
            foreach (BsonDocument d in MyCategories())
                if (string.Equals(d["Name"].AsString, name, StringComparison.OrdinalIgnoreCase))
                    return d["CategoryId"].ToInt32();
            return AddCategory(CurrentUserId, name);
        }

        public static DataTable GetCategories()
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("CategoryId", typeof(int));
            dt.Columns.Add("Name", typeof(string));
            List<BsonDocument> list = MyCategories();
            list.Sort(delegate (BsonDocument a, BsonDocument b)
            {
                return string.Compare(a["Name"].AsString, b["Name"].AsString, StringComparison.OrdinalIgnoreCase);
            });
            foreach (BsonDocument d in list)
                dt.Rows.Add(d["CategoryId"].ToInt32(), d["Name"].AsString);
            return dt;
        }

        static string CategoryName(int id)
        {
            BsonDocument d = Col("Categories").Find(Fb.And(Mine(), Fb.Eq("CategoryId", id))).FirstOrDefault();
            return d == null ? "Uncategorized" : d["Name"].AsString;
        }

        static void InsertTransaction(DateTime date, string type, string category,
            string description, decimal amount, int refId)
        {
            BsonDocument tx = new BsonDocument();
            tx.Add("TransactionId", NextId("Transactions"));
            tx.Add("UserId", CurrentUserId);
            tx.Add("Date", Day(date));
            tx.Add("Type", type);
            tx.Add("Category", category);
            tx.Add("Description", description);
            tx.Add("Amount", new BsonDecimal128(amount));
            tx.Add("RefId", refId);
            Col("Transactions").InsertOne(tx);
        }

        public static void AddIncome(DateTime date, string source, decimal amount)
        {
            int id = NextId("Income");
            BsonDocument inc = new BsonDocument();
            inc.Add("IncomeId", id);
            inc.Add("UserId", CurrentUserId);
            inc.Add("Date", Day(date));
            inc.Add("Source", source);
            inc.Add("Amount", new BsonDecimal128(amount));
            Col("Income").InsertOne(inc);
            InsertTransaction(date, "Income", "Income", source, amount, id);
        }

        public static void AddExpense(DateTime date, int categoryId, string description, decimal amount)
        {
            int id = NextId("Expenses");
            BsonDocument exp = new BsonDocument();
            exp.Add("ExpenseId", id);
            exp.Add("UserId", CurrentUserId);
            exp.Add("Date", Day(date));
            exp.Add("CategoryId", categoryId);
            exp.Add("Description", description);
            exp.Add("Amount", new BsonDecimal128(amount));
            Col("Expenses").InsertOne(exp);
            InsertTransaction(date, "Expense", CategoryName(categoryId), description, amount, id);
        }

        public static void DeleteTransaction(int transactionId)
        {
            FilterDefinition<BsonDocument> byId = Fb.And(Mine(), Fb.Eq("TransactionId", transactionId));
            BsonDocument tx = Col("Transactions").Find(byId).FirstOrDefault();
            if (tx == null) return;

            int refId = tx["RefId"].ToInt32();
            if (tx["Type"].AsString == "Income")
                Col("Income").DeleteOne(Fb.And(Mine(), Fb.Eq("IncomeId", refId)));
            else
                Col("Expenses").DeleteOne(Fb.And(Mine(), Fb.Eq("ExpenseId", refId)));

            Col("Transactions").DeleteOne(byId);
        }

        public static void LoadExample()
        {
            DateTime today = DateTime.Today;
            AddIncome(today, "Monthly Salary", 15000m);
            AddExpense(today, EnsureCategory("Food"), "Food", 3000m);
            AddExpense(today, EnsureCategory("Transportation"), "Transportation", 1500m);
            AddExpense(today, EnsureCategory("Electricity"), "Electricity", 1200m);
            AddExpense(today, EnsureCategory("Internet"), "Internet", 1000m);
        }

        public static decimal Total(string type)
        {
            decimal sum = 0;
            List<BsonDocument> docs = Col("Transactions").Find(Fb.And(Mine(), Fb.Eq("Type", type))).ToList();
            foreach (BsonDocument d in docs)
                sum += d["Amount"].ToDecimal();
            return sum;
        }

        public static decimal[] GetMonthlyExpenses(int year)
        {
            decimal[] totals = new decimal[12];
            DateTime start = new DateTime(year, 1, 1);

            List<FilterDefinition<BsonDocument>> filters = new List<FilterDefinition<BsonDocument>>();
            filters.Add(Mine());
            filters.Add(Fb.Eq("Type", "Expense"));
            filters.Add(Fb.Gte("Date", Day(start)));
            filters.Add(Fb.Lt("Date", Day(start.AddYears(1))));

            List<BsonDocument> docs = Col("Transactions").Find(Fb.And(filters)).ToList();
            foreach (BsonDocument d in docs)
            {
                int month = d["Date"].ToLocalTime().Month;
                totals[month - 1] += d["Amount"].ToDecimal();
            }
            return totals;
        }

        public static DataTable GetTransactions(string search, string type, DateTime? from, DateTime? to)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("TransactionId", typeof(int));
            dt.Columns.Add("Date", typeof(DateTime));
            dt.Columns.Add("Type", typeof(string));
            dt.Columns.Add("Category", typeof(string));
            dt.Columns.Add("Description", typeof(string));
            dt.Columns.Add("Amount", typeof(decimal));

            List<FilterDefinition<BsonDocument>> filters = new List<FilterDefinition<BsonDocument>>();
            filters.Add(Mine());
            if (!string.IsNullOrEmpty(type) && type != "All")
                filters.Add(Fb.Eq("Type", type));
            if (from.HasValue)
                filters.Add(Fb.Gte("Date", Day(from.Value)));
            if (to.HasValue)
                filters.Add(Fb.Lt("Date", Day(to.Value.AddDays(1))));

            List<BsonDocument> docs = Col("Transactions").Find(Fb.And(filters)).ToList();

            List<BsonDocument> rows = new List<BsonDocument>();
            foreach (BsonDocument d in docs)
            {
                if (!string.IsNullOrEmpty(search))
                {
                    string hay = d["Description"].AsString + " " + d["Category"].AsString + " "
                        + d["Type"].AsString + " " + d["Amount"].ToDecimal();
                    if (hay.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }
                rows.Add(d);
            }

            rows.Sort(delegate (BsonDocument a, BsonDocument b)
            {
                int c = b["Date"].ToLocalTime().CompareTo(a["Date"].ToLocalTime());
                return c != 0 ? c : b["TransactionId"].ToInt32().CompareTo(a["TransactionId"].ToInt32());
            });

            foreach (BsonDocument d in rows)
                dt.Rows.Add(
                    d["TransactionId"].ToInt32(),
                    d["Date"].ToLocalTime().Date,
                    d["Type"].AsString,
                    d["Category"].AsString,
                    d["Description"].AsString,
                    d["Amount"].ToDecimal());
            return dt;
        }
    }

    static class UI
    {
        public static readonly Color Blue = Color.FromArgb(37, 99, 235);
        public static readonly Color Green = Color.FromArgb(22, 163, 74);
        public static readonly Color Red = Color.FromArgb(220, 38, 38);
        public static readonly Color Gray = Color.FromArgb(100, 116, 139);
        public static readonly Color Dark = Color.FromArgb(30, 41, 59);

        public static string Peso(decimal v)
        {
            return "\u20B1" + v.ToString("N2", CultureInfo.InvariantCulture);
        }

        public static Label L(Control p, string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text; l.Left = x; l.Top = y; l.Width = w; l.Height = 24;
            l.TextAlign = ContentAlignment.MiddleLeft;
            p.Controls.Add(l);
            return l;
        }

        public static TextBox T(Control p, int x, int y, int w)
        {
            TextBox t = new TextBox();
            t.Left = x; t.Top = y; t.Width = w;
            p.Controls.Add(t);
            return t;
        }

        public static DateTimePicker D(Control p, int x, int y, int w)
        {
            DateTimePicker d = new DateTimePicker();
            d.Left = x; d.Top = y; d.Width = w;
            d.Format = DateTimePickerFormat.Short;
            p.Controls.Add(d);
            return d;
        }

        public static ComboBox C(Control p, int x, int y, int w)
        {
            ComboBox c = new ComboBox();
            c.Left = x; c.Top = y; c.Width = w;
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            p.Controls.Add(c);
            return c;
        }

        public static Button B(Control p, string text, int x, int y, int w, Color color)
        {
            Button b = new Button();
            b.Text = text; b.Left = x; b.Top = y; b.Width = w; b.Height = 34;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = color;
            b.ForeColor = Color.White;
            b.Cursor = Cursors.Hand;
            p.Controls.Add(b);
            return b;
        }

        public static CheckBox K(Control p, string text, int x, int y, int w)
        {
            CheckBox k = new CheckBox();
            k.Text = text; k.Left = x; k.Top = y; k.Width = w; k.Height = 24;
            k.Cursor = Cursors.Hand;
            p.Controls.Add(k);
            return k;
        }

        public static DataGridView G(Control p, int x, int y, int w, int h)
        {
            DataGridView g = new DataGridView();
            g.Left = x; g.Top = y; g.Width = w; g.Height = h;
            g.ReadOnly = true;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.MultiSelect = false;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.RowHeadersVisible = false;
            g.BackgroundColor = Color.White;
            g.BorderStyle = BorderStyle.FixedSingle;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersDefaultCellStyle.BackColor = Dark;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Dark;
            g.ColumnHeadersDefaultCellStyle.SelectionForeColor = Color.White;
            p.Controls.Add(g);
            return g;
        }

        public static bool TryAmount(string s, out decimal v)
        {
            s = (s ?? "").Replace("\u20B1", "").Replace(",", "").Trim();
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out v) && v > 0;
        }

        public static void Info(string m)
        {
            MessageBox.Show(m, "Expense Tracking System", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static void Warn(string m)
        {
            MessageBox.Show(m, "Expense Tracking System", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public static void BindTx(DataGridView g, DataTable dt)
        {
            g.DataSource = dt;
            if (g.Columns.Contains("TransactionId")) g.Columns["TransactionId"].Visible = false;
            if (g.Columns.Contains("Date")) g.Columns["Date"].DefaultCellStyle.Format = "MMM dd, yyyy";
            if (g.Columns.Contains("Amount"))
            {
                g.Columns["Amount"].DefaultCellStyle.Format = "N2";
                g.Columns["Amount"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            if (g.Columns.Contains("Type"))
            {
                foreach (DataGridViewRow row in g.Rows)
                {
                    string t = row.Cells["Type"].Value as string;
                    row.DefaultCellStyle.ForeColor = (t == "Income") ? Green : Red;
                }
            }
        }
    }

    class LoginForm : Form
    {
        TextBox txtUser, txtPass;

        public LoginForm()
        {
            Text = "Expense Tracking System - Login";
            ClientSize = new Size(380, 340);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;

            Label title = new Label();
            title.Text = "Expense Tracking System";
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.ForeColor = UI.Dark;
            title.Left = 20; title.Top = 20; title.Width = 340; title.Height = 36;
            title.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(title);

            Label sub = new Label();
            sub.Text = "Please log in to continue";
            sub.ForeColor = UI.Gray;
            sub.Left = 20; sub.Top = 58; sub.Width = 340; sub.Height = 24;
            sub.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(sub);

            UI.L(this, "Username", 40, 100, 300);
            txtUser = UI.T(this, 40, 124, 300);
            txtUser.MaxLength = 15;
            UI.L(this, "Password", 40, 165, 300);
            txtPass = UI.T(this, 40, 189, 300);
            txtPass.MaxLength = 12;
            txtPass.UseSystemPasswordChar = true;
            CheckBox chkShow = UI.K(this, "Show password", 40, 213, 150);
            chkShow.CheckedChanged += delegate { txtPass.UseSystemPasswordChar = !chkShow.Checked; };

            LinkLabel lnkForgot = new LinkLabel();
            lnkForgot.Text = "Forgot password?";
            lnkForgot.Left = 200; lnkForgot.Top = 213; lnkForgot.Width = 140; lnkForgot.Height = 24;
            lnkForgot.TextAlign = ContentAlignment.MiddleRight;
            lnkForgot.Cursor = Cursors.Hand;
            Controls.Add(lnkForgot);
            lnkForgot.Click += delegate
            {
                using (ForgotPasswordForm f = new ForgotPasswordForm())
                {
                    if (f.ShowDialog() == DialogResult.OK)
                    {
                        txtPass.Clear();
                        txtPass.Focus();
                    }
                }
            };

            Button btnLogin = UI.B(this, "Login", 40, 240, 300, UI.Blue);
            Button btnReg = UI.B(this, "Create New Account", 40, 285, 300, UI.Gray);
            AcceptButton = btnLogin;

            btnLogin.Click += delegate
            {
                if (txtUser.Text.Trim() == "" || txtPass.Text == "")
                {
                    UI.Warn("Please enter your username and password.");
                    return;
                }
                if (Db.Login(txtUser.Text.Trim(), txtPass.Text))
                {
                    DialogResult = DialogResult.OK;
                }
                else
                {
                    UI.Warn("Invalid username or password.");
                }
            };

            btnReg.Click += delegate
            {
                using (RegisterForm reg = new RegisterForm())
                {
                    if (reg.ShowDialog() == DialogResult.OK)
                    {
                        txtUser.Text = reg.NewUsername;
                        txtPass.Clear();
                        txtPass.Focus();
                    }
                }
            };
        }
    }

    class RegisterForm : Form
    {
        TextBox txtName, txtUser, txtPass, txtConfirm, txtAnswer;
        ComboBox cmbQuestion;
        public string NewUsername = "";

        public RegisterForm()
        {
            Text = "Create New Account";
            ClientSize = new Size(380, 560);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;

            Label title = new Label();
            title.Text = "User Registration";
            title.Font = new Font("Segoe UI", 15f, FontStyle.Bold);
            title.ForeColor = UI.Dark;
            title.Left = 20; title.Top = 20; title.Width = 340; title.Height = 34;
            title.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(title);

            UI.L(this, "Full Name", 40, 70, 300);
            txtName = UI.T(this, 40, 94, 300);
            UI.L(this, "Username (8-15 characters, no spaces)", 40, 130, 300);
            txtUser = UI.T(this, 40, 154, 300);
            txtUser.MaxLength = 15;
            UI.L(this, "Password (8-12 characters)", 40, 190, 300);
            txtPass = UI.T(this, 40, 214, 300);
            txtPass.MaxLength = 12;
            txtPass.UseSystemPasswordChar = true;
            UI.L(this, "Confirm Password", 40, 250, 300);
            txtConfirm = UI.T(this, 40, 274, 300);
            txtConfirm.MaxLength = 12;
            txtConfirm.UseSystemPasswordChar = true;
            CheckBox chkShow = UI.K(this, "Show password", 40, 302, 300);
            chkShow.CheckedChanged += delegate
            {
                txtPass.UseSystemPasswordChar = !chkShow.Checked;
                txtConfirm.UseSystemPasswordChar = !chkShow.Checked;
            };

            UI.L(this, "Security Question (for forgot password)", 40, 336, 300);
            cmbQuestion = UI.C(this, 40, 360, 300);
            cmbQuestion.Items.AddRange(Db.SecurityQuestions);
            cmbQuestion.SelectedIndex = 0;
            UI.L(this, "Answer", 40, 396, 300);
            txtAnswer = UI.T(this, 40, 420, 300);

            Button btnOk = UI.B(this, "Register", 40, 465, 300, UI.Green);
            Button btnCancel = UI.B(this, "Cancel", 40, 510, 300, UI.Gray);
            AcceptButton = btnOk;
            CancelButton = btnCancel;

            btnOk.Click += delegate
            {
                if (txtName.Text.Trim() == "" || txtUser.Text.Trim() == "" || txtPass.Text == "")
                {
                    UI.Warn("Please fill in all fields.");
                    return;
                }
                string uname = txtUser.Text.Trim();
                if (uname.Length < 8 || uname.Length > 15)
                {
                    UI.Warn("Username must be 8 to 15 characters long.");
                    return;
                }
                if (uname.IndexOf(' ') >= 0)
                {
                    UI.Warn("Username must not contain spaces.");
                    return;
                }
                if (txtPass.Text.Length < 8 || txtPass.Text.Length > 12)
                {
                    UI.Warn("Password must be 8 to 12 characters long.");
                    return;
                }
                if (txtPass.Text != txtConfirm.Text)
                {
                    UI.Warn("Passwords do not match.");
                    return;
                }
                if (txtAnswer.Text.Trim().Length < 2)
                {
                    UI.Warn("Please enter an answer to the security question.");
                    return;
                }
                string err = Db.Register(txtName.Text.Trim(), txtUser.Text.Trim(), txtPass.Text,
                    cmbQuestion.Text, txtAnswer.Text);
                if (err != null)
                {
                    UI.Warn(err);
                    return;
                }
                NewUsername = txtUser.Text.Trim();
                UI.Info("Account created! You can now log in.");
                DialogResult = DialogResult.OK;
            };

            btnCancel.Click += delegate { DialogResult = DialogResult.Cancel; };
        }
    }

    class ForgotPasswordForm : Form
    {
        TextBox txtUser, txtAnswer, txtNew, txtConfirm;
        Label lblQuestion;
        CheckBox chkShow;
        Button btnReset;

        public ForgotPasswordForm()
        {
            Text = "Forgot Password";
            ClientSize = new Size(380, 530);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;

            Label title = new Label();
            title.Text = "Forgot Password";
            title.Font = new Font("Segoe UI", 15f, FontStyle.Bold);
            title.ForeColor = UI.Dark;
            title.Left = 20; title.Top = 20; title.Width = 340; title.Height = 34;
            title.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(title);

            UI.L(this, "Username", 40, 70, 300);
            txtUser = UI.T(this, 40, 94, 300);
            txtUser.MaxLength = 15;
            Button btnFind = UI.B(this, "Find My Account", 40, 130, 300, UI.Blue);

            lblQuestion = new Label();
            lblQuestion.Left = 40; lblQuestion.Top = 178; lblQuestion.Width = 300; lblQuestion.Height = 44;
            lblQuestion.ForeColor = UI.Dark;
            lblQuestion.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            Controls.Add(lblQuestion);

            UI.L(this, "Your Answer", 40, 226, 300);
            txtAnswer = UI.T(this, 40, 250, 300);
            UI.L(this, "New Password (8-12 characters)", 40, 286, 300);
            txtNew = UI.T(this, 40, 310, 300);
            txtNew.MaxLength = 12;
            txtNew.UseSystemPasswordChar = true;
            UI.L(this, "Confirm New Password", 40, 346, 300);
            txtConfirm = UI.T(this, 40, 370, 300);
            txtConfirm.MaxLength = 12;
            txtConfirm.UseSystemPasswordChar = true;
            chkShow = UI.K(this, "Show password", 40, 398, 300);
            chkShow.CheckedChanged += delegate
            {
                txtNew.UseSystemPasswordChar = !chkShow.Checked;
                txtConfirm.UseSystemPasswordChar = !chkShow.Checked;
            };

            btnReset = UI.B(this, "Reset Password", 40, 432, 300, UI.Green);
            Button btnCancel = UI.B(this, "Cancel", 40, 477, 300, UI.Gray);
            AcceptButton = btnFind;
            CancelButton = btnCancel;
            SetStep(false);

            btnFind.Click += delegate
            {
                string name = txtUser.Text.Trim();
                if (name == "")
                {
                    UI.Warn("Please enter your username.");
                    return;
                }
                string q = Db.GetSecurityQuestion(name);
                if (q == null)
                {
                    UI.Warn("Account not found, or this account has no security question. Please create a new account.");
                    return;
                }
                lblQuestion.Text = q;
                txtUser.ReadOnly = true;
                SetStep(true);
                txtAnswer.Focus();
                AcceptButton = btnReset;
            };

            btnReset.Click += delegate
            {
                if (txtAnswer.Text.Trim() == "")
                {
                    UI.Warn("Please enter your answer.");
                    return;
                }
                if (txtNew.Text.Length < 8 || txtNew.Text.Length > 12)
                {
                    UI.Warn("Password must be 8 to 12 characters long.");
                    return;
                }
                if (txtNew.Text != txtConfirm.Text)
                {
                    UI.Warn("Passwords do not match.");
                    return;
                }
                string err = Db.ResetPassword(txtUser.Text.Trim(), txtAnswer.Text, txtNew.Text);
                if (err != null)
                {
                    UI.Warn(err);
                    return;
                }
                UI.Info("Password reset successful! You can now log in with your new password.");
                DialogResult = DialogResult.OK;
            };

            btnCancel.Click += delegate { DialogResult = DialogResult.Cancel; };
        }

        void SetStep(bool enabled)
        {
            txtAnswer.Enabled = enabled;
            txtNew.Enabled = enabled;
            txtConfirm.Enabled = enabled;
            chkShow.Enabled = enabled;
            btnReset.Enabled = enabled;
        }
    }

    class BarChartPanel : Panel
    {
        public decimal[] Values = new decimal[0];
        public string[] Labels = new string[0];

        public BarChartPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.White;
        }

        static string Short(decimal v)
        {
            string text;
            if (v >= 1000000m) text = (v / 1000000m).ToString("0.##", CultureInfo.InvariantCulture) + "M";
            else if (v >= 1000m) text = (v / 1000m).ToString("0.##", CultureInfo.InvariantCulture) + "K";
            else text = v.ToString("0.##", CultureInfo.InvariantCulture);
            return "\u20B1" + text;
        }

        static decimal NiceMax(decimal max)
        {
            double m = (double)max;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(m)));
            double n = m / mag;
            double[] steps = new double[] { 1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 };
            double nice = 10;
            foreach (double st in steps)
            {
                if (n <= st) { nice = st; break; }
            }
            return (decimal)(nice * mag);
        }

        static GraphicsPath TopRounded(float x, float y, float w, float h, float r)
        {
            GraphicsPath path = new GraphicsPath();
            if (r < 1f)
            {
                path.AddRectangle(new RectangleF(x, y, w, h));
                return path;
            }
            float d = r * 2f;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddLine(x + w, y + r, x + w, y + h);
            path.AddLine(x + w, y + h, x, y + h);
            path.CloseFigure();
            return path;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float left = 70f, right = 20f, top = 40f, bottom = 40f;
            float w = Width - left - right;
            float h = Height - top - bottom;
            if (w < 60f || h < 60f || Values == null || Values.Length == 0) return;

            decimal max = 0;
            foreach (decimal v in Values) if (v > max) max = v;

            Color axisColor = Color.FromArgb(100, 116, 139);
            using (Font small = new Font("Segoe UI", 9f))
            using (Font bold = new Font("Segoe UI", 9f, FontStyle.Bold))
            using (Brush axisBrush = new SolidBrush(axisColor))
            using (Brush darkBrush = new SolidBrush(UI.Dark))
            using (Pen gridPen = new Pen(Color.FromArgb(203, 213, 225)))
            using (StringFormat center = new StringFormat())
            using (StringFormat far = new StringFormat())
            {
                gridPen.DashStyle = DashStyle.Dash;
                center.Alignment = StringAlignment.Center;
                far.Alignment = StringAlignment.Far;
                far.LineAlignment = StringAlignment.Center;

                if (max <= 0)
                {
                    g.DrawLine(gridPen, left, top + h, left + w, top + h);
                    using (StringFormat mid = new StringFormat())
                    {
                        mid.Alignment = StringAlignment.Center;
                        mid.LineAlignment = StringAlignment.Center;
                        g.DrawString("No expenses recorded for this year.", small, axisBrush,
                            new RectangleF(left, top, w, h), mid);
                    }
                    return;
                }

                decimal niceMax = NiceMax(max);
                int lines = 4;
                for (int i = 0; i <= lines; i++)
                {
                    float y = top + h - (h * i / lines);
                    g.DrawLine(gridPen, left, y, left + w, y);
                    decimal value = niceMax * i / lines;
                    g.DrawString(Short(value), small, axisBrush,
                        new RectangleF(0, y - 10, left - 8, 20), far);
                }

                int n = Values.Length;
                float slot = w / n;
                float barW = Math.Min(slot * 0.6f, 60f);

                using (Brush barBrush = new SolidBrush(UI.Blue))
                {
                    for (int i = 0; i < n; i++)
                    {
                        float cx = left + i * slot + slot / 2f;
                        float barX = cx - barW / 2f;

                        if (Values[i] > 0)
                        {
                            float barH = (float)(Values[i] / niceMax) * h;
                            if (barH < 2f) barH = 2f;
                            float y = top + h - barH;
                            float radius = Math.Min(8f, Math.Min(barW / 2f, barH));
                            using (GraphicsPath path = TopRounded(barX, y, barW, barH, radius))
                                g.FillPath(barBrush, path);
                            g.DrawString(Short(Values[i]), bold, darkBrush,
                                new RectangleF(cx - slot / 2f, y - 22f, slot, 20f), center);
                        }

                        string label = (Labels != null && i < Labels.Length) ? Labels[i] : (i + 1).ToString();
                        g.DrawString(label, small, axisBrush,
                            new RectangleF(cx - slot / 2f, top + h + 8f, slot, 22f), center);
                    }
                }
            }
        }
    }

    class MainForm : Form
    {
        public bool LogoutRequested = false;

        const decimal LowBalanceLimit = 1000m;

        Label lblIncome, lblExpense, lblBalance;
        Panel balanceCard;
        Panel pnlWarn;
        Label lblWarnIcon, lblWarnTitle, lblWarnText;
        TabControl tabs;

        DateTimePicker dtIncome;
        TextBox txtIncSource, txtIncAmount;

        DateTimePicker dtExp;
        ComboBox cmbExpCat;
        TextBox txtExpDesc, txtExpAmount;

        TextBox txtCat;
        DataGridView gridCat;

        TextBox txtSearch;
        ComboBox cmbType;
        DateTimePicker dtFrom, dtTo;
        DataGridView gridTx;
        Label lblFilterTotal;

        ComboBox cmbReport;
        DateTimePicker dtReport;
        TextBox txtReport;
        DataGridView gridRep;

        static readonly string[] MonthNames = new string[]
            { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
        ComboBox cmbYear;
        BarChartPanel chart;
        Label lblChartSummary;

        public MainForm()
        {
            Text = "Expense Tracking System";
            ClientSize = new Size(1000, 660);
            MinimumSize = new Size(900, 600);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.FromArgb(243, 244, 246);

            tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            Controls.Add(tabs);

            BuildTopPanel();
            BuildIncomeTab();
            BuildExpenseTab();
            BuildCategoryTab();
            BuildTransactionTab();
            BuildReportTab();
            BuildChartTab();

            RefreshAll();
            GenerateReport();
        }

        TabPage NewTab(string title)
        {
            TabPage p = new TabPage(title);
            p.BackColor = Color.White;
            tabs.TabPages.Add(p);
            return p;
        }

        void BuildTopPanel()
        {
            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = 130;
            top.BackColor = UI.Dark;
            Controls.Add(top);

            Label title = new Label();
            title.Text = "Expense Tracking System";
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.Left = 20; title.Top = 8; title.Width = 380; title.Height = 34;
            top.Controls.Add(title);

            Label welcome = new Label();
            welcome.Text = "Welcome, " + Db.CurrentName;
            welcome.ForeColor = Color.FromArgb(203, 213, 225);
            welcome.Left = 22; welcome.Top = 42; welcome.Width = 380; welcome.Height = 24;
            top.Controls.Add(welcome);

            Button logout = UI.B(top, "Logout", 860, 15, 110, UI.Red);
            logout.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            logout.Click += delegate
            {
                LogoutRequested = true;
                Db.Logout();
                Close();
            };

            lblIncome = Card(top, 640, "Total Income", UI.Green);
            lblExpense = Card(top, 330, "Total Expenses", UI.Red);
            lblBalance = Card(top, 20, "Remaining Balance", UI.Blue);
            balanceCard = (Panel)lblBalance.Parent;

            pnlWarn = new Panel();
            pnlWarn.Left = 410; pnlWarn.Top = 12; pnlWarn.Width = 430; pnlWarn.Height = 52;
            pnlWarn.Visible = false;
            top.Controls.Add(pnlWarn);

            lblWarnIcon = new Label();
            lblWarnIcon.Text = "\u26A0";
            lblWarnIcon.Font = new Font("Segoe UI Symbol", 22f);
            lblWarnIcon.Left = 6; lblWarnIcon.Top = 6; lblWarnIcon.Width = 48; lblWarnIcon.Height = 40;
            lblWarnIcon.TextAlign = ContentAlignment.MiddleCenter;
            pnlWarn.Controls.Add(lblWarnIcon);

            lblWarnTitle = new Label();
            lblWarnTitle.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            lblWarnTitle.Left = 58; lblWarnTitle.Top = 5; lblWarnTitle.Width = 365; lblWarnTitle.Height = 22;
            pnlWarn.Controls.Add(lblWarnTitle);

            lblWarnText = new Label();
            lblWarnText.Font = new Font("Segoe UI", 9f);
            lblWarnText.Left = 58; lblWarnText.Top = 27; lblWarnText.Width = 365; lblWarnText.Height = 20;
            pnlWarn.Controls.Add(lblWarnText);
        }

        Label Card(Panel parent, int x, string caption, Color color)
        {
            Panel pn = new Panel();
            pn.Left = x; pn.Top = 72; pn.Width = 290; pn.Height = 50;
            pn.BackColor = color;
            parent.Controls.Add(pn);

            Label l1 = new Label();
            l1.Text = caption;
            l1.Left = 8; l1.Top = 2; l1.Width = 270; l1.Height = 18;
            l1.ForeColor = Color.White;
            l1.Font = new Font("Segoe UI", 9f);
            pn.Controls.Add(l1);

            Label l2 = new Label();
            l2.Left = 8; l2.Top = 18; l2.Width = 270; l2.Height = 30;
            l2.ForeColor = Color.White;
            l2.Font = new Font("Segoe UI", 15f, FontStyle.Bold);
            pn.Controls.Add(l2);
            return l2;
        }

        void BuildIncomeTab()
        {
            TabPage pg = NewTab("Add Income");
            UI.L(pg, "Date", 30, 30, 120);
            dtIncome = UI.D(pg, 160, 28, 250);
            UI.L(pg, "Description", 30, 75, 130);
            txtIncSource = UI.T(pg, 160, 73, 250);
            UI.L(pg, "Amount (\u20B1)", 30, 120, 120);
            txtIncAmount = UI.T(pg, 160, 118, 250);

            Button add = UI.B(pg, "Add Income", 160, 170, 250, UI.Green);
            add.Click += delegate
            {
                decimal amt;
                if (txtIncSource.Text.Trim() == "")
                {
                    UI.Warn("Please enter a description (e.g. Monthly Salary).");
                    return;
                }
                if (!UI.TryAmount(txtIncAmount.Text, out amt))
                {
                    UI.Warn("Please enter a valid amount greater than 0.");
                    return;
                }
                Db.AddIncome(dtIncome.Value.Date, txtIncSource.Text.Trim(), amt);
                txtIncSource.Clear();
                txtIncAmount.Clear();
                RefreshAll();
                UI.Info("Income record added.");
            };
        }

        void BuildExpenseTab()
        {
            TabPage pg = NewTab("Add Expense");
            UI.L(pg, "Date", 30, 30, 120);
            dtExp = UI.D(pg, 160, 28, 250);
            UI.L(pg, "Category", 30, 75, 120);
            cmbExpCat = UI.C(pg, 160, 73, 250);
            cmbExpCat.DisplayMember = "Name";
            cmbExpCat.ValueMember = "CategoryId";
            UI.L(pg, "Description", 30, 120, 120);
            txtExpDesc = UI.T(pg, 160, 118, 250);
            UI.L(pg, "Amount (\u20B1)", 30, 165, 120);
            txtExpAmount = UI.T(pg, 160, 163, 250);

            Button add = UI.B(pg, "Add Expense", 160, 215, 250, UI.Red);
            add.Click += delegate
            {
                decimal amt;
                if (cmbExpCat.SelectedValue == null)
                {
                    UI.Warn("Please add a category first (Categories tab).");
                    return;
                }
                if (!UI.TryAmount(txtExpAmount.Text, out amt))
                {
                    UI.Warn("Please enter a valid amount greater than 0.");
                    return;
                }
                int catId = Convert.ToInt32(cmbExpCat.SelectedValue);
                string desc = txtExpDesc.Text.Trim();
                if (desc == "") desc = cmbExpCat.Text;
                Db.AddExpense(dtExp.Value.Date, catId, desc, amt);
                txtExpDesc.Clear();
                txtExpAmount.Clear();
                RefreshAll();
                UI.Info("Expense record added.");
            };
        }

        void BuildCategoryTab()
        {
            TabPage pg = NewTab("Categories");
            UI.L(pg, "Category Name", 30, 25, 120);
            txtCat = UI.T(pg, 160, 23, 220);

            Button add = UI.B(pg, "Add", 395, 20, 90, UI.Green);
            Button upd = UI.B(pg, "Update", 495, 20, 90, UI.Blue);
            Button del = UI.B(pg, "Delete", 595, 20, 90, UI.Red);

            UI.L(pg, "Tip: click a category in the list to edit or delete it.", 30, 65, 500).ForeColor = UI.Gray;
            gridCat = UI.G(pg, 30, 100, 655, 330);

            gridCat.CellClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0)
                    txtCat.Text = Convert.ToString(gridCat.Rows[e.RowIndex].Cells["Name"].Value);
            };

            add.Click += delegate
            {
                if (txtCat.Text.Trim() == "") { UI.Warn("Please enter a category name."); return; }
                string err = Db.AddCategory(txtCat.Text.Trim());
                if (err != null) { UI.Warn(err); return; }
                txtCat.Clear();
                RefreshAll();
            };

            upd.Click += delegate
            {
                if (gridCat.CurrentRow == null) { UI.Warn("Select a category from the list first."); return; }
                if (txtCat.Text.Trim() == "") { UI.Warn("Please enter a category name."); return; }
                int id = Convert.ToInt32(gridCat.CurrentRow.Cells["CategoryId"].Value);
                string err = Db.UpdateCategory(id, txtCat.Text.Trim());
                if (err != null) { UI.Warn(err); return; }
                txtCat.Clear();
                RefreshAll();
            };

            del.Click += delegate
            {
                if (gridCat.CurrentRow == null) { UI.Warn("Select a category from the list first."); return; }
                if (MessageBox.Show("Delete this category?", "Confirm", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes) return;
                int id = Convert.ToInt32(gridCat.CurrentRow.Cells["CategoryId"].Value);
                string err = Db.DeleteCategory(id);
                if (err != null) { UI.Warn(err); return; }
                txtCat.Clear();
                RefreshAll();
            };
        }

        void BuildTransactionTab()
        {
            TabPage pg = NewTab("Transactions");

            UI.L(pg, "Search", 15, 15, 55);
            txtSearch = UI.T(pg, 72, 13, 180);
            UI.L(pg, "Type", 265, 15, 45);
            cmbType = UI.C(pg, 312, 13, 110);
            cmbType.Items.AddRange(new object[] { "All", "Income", "Expense" });
            cmbType.SelectedIndex = 0;
            UI.L(pg, "From", 435, 15, 45);
            dtFrom = UI.D(pg, 482, 13, 120);
            dtFrom.ShowCheckBox = true;
            dtFrom.Checked = false;
            UI.L(pg, "To", 615, 15, 30);
            dtTo = UI.D(pg, 650, 13, 120);
            dtTo.ShowCheckBox = true;
            dtTo.Checked = false;

            Button filter = UI.B(pg, "Search / Filter", 15, 52, 130, UI.Blue);
            Button reset = UI.B(pg, "Reset", 155, 52, 90, UI.Gray);
            Button del = UI.B(pg, "Delete Selected", 255, 52, 140, UI.Red);
            Button example = UI.B(pg, "Load Example Data", 405, 52, 160, UI.Green);

            gridTx = UI.G(pg, 15, 100, 950, 355);
            gridTx.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            lblFilterTotal = UI.L(pg, "", 15, 462, 950);
            lblFilterTotal.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            lblFilterTotal.Font = new Font("Segoe UI", 10f, FontStyle.Bold);

            filter.Click += delegate { ApplyFilter(); };
            reset.Click += delegate
            {
                txtSearch.Clear();
                cmbType.SelectedIndex = 0;
                dtFrom.Checked = false;
                dtTo.Checked = false;
                ApplyFilter();
            };
            del.Click += delegate
            {
                if (gridTx.CurrentRow == null) { UI.Warn("Select a transaction first."); return; }
                if (MessageBox.Show("Delete the selected transaction?", "Confirm",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                int id = Convert.ToInt32(gridTx.CurrentRow.Cells["TransactionId"].Value);
                Db.DeleteTransaction(id);
                RefreshAll();
            };
            example.Click += delegate
            {
                if (MessageBox.Show(
                    "Add example records?\n\nMonthly Salary \u20B115,000\nFood \u20B13,000\nTransportation \u20B11,500\nElectricity \u20B11,200\nInternet \u20B11,000\n\nRemaining Balance: \u20B18,300",
                    "Load Example Data", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                Db.LoadExample();
                RefreshAll();
            };
            txtSearch.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { ApplyFilter(); e.SuppressKeyPress = true; }
            };
        }

        void ApplyFilter()
        {
            DateTime? from = dtFrom.Checked ? (DateTime?)dtFrom.Value.Date : null;
            DateTime? to = dtTo.Checked ? (DateTime?)dtTo.Value.Date : null;
            DataTable dt = Db.GetTransactions(txtSearch.Text.Trim(), cmbType.Text, from, to);
            UI.BindTx(gridTx, dt);

            decimal inc = 0, exp = 0;
            foreach (DataRow r in dt.Rows)
            {
                if ((string)r["Type"] == "Income") inc += (decimal)r["Amount"];
                else exp += (decimal)r["Amount"];
            }
            lblFilterTotal.Text = "Showing " + dt.Rows.Count + " record(s)   |   Income: " + UI.Peso(inc)
                + "   |   Expenses: " + UI.Peso(exp) + "   |   Balance: " + UI.Peso(inc - exp);
        }

        void BuildReportTab()
        {
            TabPage pg = NewTab("Reports");
            UI.L(pg, "Report Type", 15, 15, 90);
            cmbReport = UI.C(pg, 108, 13, 120);
            cmbReport.Items.AddRange(new object[] { "Daily", "Weekly", "Monthly" });
            cmbReport.SelectedIndex = 0;
            UI.L(pg, "Date", 245, 15, 45);
            dtReport = UI.D(pg, 292, 13, 140);
            Button gen = UI.B(pg, "Generate Report", 450, 10, 160, UI.Blue);

            txtReport = UI.T(pg, 15, 60, 950);
            txtReport.Multiline = true;
            txtReport.ReadOnly = true;
            txtReport.Height = 150;
            txtReport.Font = new Font("Consolas", 10f);
            txtReport.BackColor = Color.FromArgb(248, 250, 252);
            txtReport.ScrollBars = ScrollBars.Vertical;
            txtReport.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            gridRep = UI.G(pg, 15, 220, 950, 240);
            gridRep.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            gen.Click += delegate { GenerateReport(); };
        }

        void BuildChartTab()
        {
            TabPage pg = NewTab("Monthly Expenses");

            UI.L(pg, "Year", 15, 15, 40);
            cmbYear = UI.C(pg, 60, 13, 100);
            int thisYear = DateTime.Today.Year;
            for (int y = thisYear - 5; y <= thisYear + 1; y++) cmbYear.Items.Add(y);
            cmbYear.SelectedItem = thisYear;

            lblChartSummary = UI.L(pg, "", 180, 15, 780);
            lblChartSummary.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            lblChartSummary.ForeColor = UI.Dark;

            chart = new BarChartPanel();
            chart.Left = 15; chart.Top = 55; chart.Width = 950; chart.Height = 420;
            chart.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            chart.Labels = MonthNames;
            pg.Controls.Add(chart);

            cmbYear.SelectedIndexChanged += delegate { RefreshChart(); };
        }

        void RefreshChart()
        {
            if (cmbYear == null || chart == null || cmbYear.SelectedItem == null) return;
            int year = Convert.ToInt32(cmbYear.SelectedItem);
            decimal[] vals = Db.GetMonthlyExpenses(year);
            chart.Values = vals;
            chart.Invalidate();

            decimal total = 0, highest = 0;
            int highIndex = 0;
            for (int i = 0; i < vals.Length; i++)
            {
                total += vals[i];
                if (vals[i] > highest) { highest = vals[i]; highIndex = i; }
            }
            if (total <= 0)
                lblChartSummary.Text = "No expenses recorded for " + year + ".";
            else
                lblChartSummary.Text = year + " total expenses: " + UI.Peso(total)
                    + "   |   Highest month: " + MonthNames[highIndex] + " (" + UI.Peso(highest) + ")";
        }

        void GenerateReport()
        {
            DateTime d = dtReport.Value.Date;
            DateTime from, to;
            string mode = cmbReport.Text;

            if (mode == "Daily")
            {
                from = d; to = d;
            }
            else if (mode == "Weekly")
            {
                int diff = ((int)d.DayOfWeek + 6) % 7;
                from = d.AddDays(-diff);
                to = from.AddDays(6);
            }
            else
            {
                from = new DateTime(d.Year, d.Month, 1);
                to = from.AddMonths(1).AddDays(-1);
            }

            DataTable dt = Db.GetTransactions(null, "All", from, to);
            decimal inc = 0, exp = 0;
            SortedDictionary<string, decimal> byCat = new SortedDictionary<string, decimal>();
            foreach (DataRow r in dt.Rows)
            {
                decimal a = (decimal)r["Amount"];
                if ((string)r["Type"] == "Income") inc += a;
                else
                {
                    exp += a;
                    string c = (string)r["Category"];
                    decimal cur;
                    byCat.TryGetValue(c, out cur);
                    byCat[c] = cur + a;
                }
            }

            StringBuilder sb = new StringBuilder();
            string range = from.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture);
            if (from != to) range += " - " + to.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture);
            sb.AppendLine(mode + " Report: " + range);
            sb.AppendLine("----------------------------------------");
            sb.AppendLine("Total Income      : " + UI.Peso(inc));
            sb.AppendLine("Total Expenses    : " + UI.Peso(exp));
            sb.AppendLine("Remaining Balance : " + UI.Peso(inc - exp));
            sb.AppendLine();
            sb.AppendLine("Expenses by Category:");
            if (byCat.Count == 0) sb.AppendLine("  (no expenses in this period)");
            foreach (KeyValuePair<string, decimal> kv in byCat)
                sb.AppendLine("  " + kv.Key.PadRight(20) + UI.Peso(kv.Value));

            txtReport.Text = sb.ToString();
            UI.BindTx(gridRep, dt);
        }

        void ShowWarning(Color back, Color fore, string title, string text)
        {
            pnlWarn.BackColor = back;
            lblWarnIcon.ForeColor = fore;
            lblWarnTitle.ForeColor = fore;
            lblWarnText.ForeColor = fore;
            lblWarnTitle.Text = title;
            lblWarnText.Text = text;
            pnlWarn.Visible = true;
        }

        void RefreshAll()
        {
            decimal inc = Db.Total("Income");
            decimal exp = Db.Total("Expense");
            decimal bal = inc - exp;
            lblIncome.Text = UI.Peso(inc);
            lblExpense.Text = UI.Peso(exp);
            lblBalance.Text = UI.Peso(bal);

            if (bal < 0)
            {
                balanceCard.BackColor = Color.FromArgb(153, 27, 27);
                ShowWarning(Color.FromArgb(185, 28, 28), Color.White,
                    "WARNING: Over budget!",
                    "Your expenses exceed your income by " + UI.Peso(-bal) + ".");
            }
            else if ((inc > 0 || exp > 0) && bal <= LowBalanceLimit)
            {
                balanceCard.BackColor = Color.FromArgb(217, 119, 6);
                ShowWarning(Color.FromArgb(251, 191, 36), Color.FromArgb(69, 26, 3),
                    "WARNING: Low balance!",
                    "Only " + UI.Peso(bal) + " left. Spend carefully.");
            }
            else
            {
                balanceCard.BackColor = UI.Blue;
                pnlWarn.Visible = false;
            }

            cmbExpCat.DataSource = Db.GetCategories();

            gridCat.DataSource = Db.GetCategories();
            if (gridCat.Columns.Contains("CategoryId")) gridCat.Columns["CategoryId"].Visible = false;
            if (gridCat.Columns.Contains("Name")) gridCat.Columns["Name"].HeaderText = "Category Name";

            ApplyFilter();
            RefreshChart();
        }
    }
}