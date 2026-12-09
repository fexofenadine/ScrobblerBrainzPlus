using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Properties = ScrobblerBrainzPlus.Properties;

namespace MusicBeePlugin
{
    //settings, config panel and helpers added by ScrobblerBrainz+
    public partial class Plugin
    {
        public const string defaultServerUrl = "https://api.listenbrainz.org/1/";
        public const string clientName = "ScrobblerBrainz+";
        public const string projectUrl = "https://github.com/fexofenadine/ScrobblerBrainzPlus";

        //setting limits
        const int minTrackLengthMax = 3600;
        const int retryCountMin = 1;
        const int retryCountMax = 20;
        const int requestTimeoutMin = 1;
        const int requestTimeoutMax = 600;

        //current settings, defaults match upstream behaviour
        public string serverUrl = defaultServerUrl;
        public bool sendNowPlaying = true;
        public bool sendMbids = true;
        public int minTrackLengthSeconds = 0;
        public int retryCount = 5;
        public int requestTimeoutSeconds = 100;
        public bool offlineCache = true;
        public bool errorLog = true;

        //settings dialog controls, only valid while the dialog is open
        TextBox serverUrlTextBox;
        TextBox minTrackLengthTextBox;
        TextBox retryCountTextBox;
        TextBox requestTimeoutTextBox;
        CheckBox sendNowPlayingCheckBox;
        CheckBox sendMbidsCheckBox;
        CheckBox offlineCacheCheckBox;
        CheckBox errorLogCheckBox;
        CheckBox syncOnStartupCheckBox;
        CheckBox syncLovesOnStartupCheckBox;
        CheckBox sendLovesCheckBox;
        CheckBox clearLovesCheckBox;
        ComboBox syncModeComboBox;
        ComboBox duplicatesComboBox;
        Button testButton;
        //tallest the settings dialog may be in pixels, 0 means most of the screen
        int configMaxHeight = 0;

        //one http client for the whole plugin, each request carries its own token and timeout
        static readonly HttpClient sharedHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        class ApiClient
        {
            readonly string token;
            readonly int timeoutSeconds;

            public ApiClient(string token, int timeoutSeconds)
            {
                this.token = token;
                this.timeoutSeconds = timeoutSeconds;
            }

            public HttpResponseMessage Get(string url)
            {
                return Send(HttpMethod.Get, url, null);
            }

            public HttpResponseMessage PostJson(string url, string json)
            {
                return Send(HttpMethod.Post, url, json);
            }

            HttpResponseMessage Send(HttpMethod method, string url, string json)
            {
                using (HttpRequestMessage request = new HttpRequestMessage(method, url))
                using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds)))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
                    if (json != null)
                    {
                        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    }
                    return sharedHttp.SendAsync(request, timeout.Token).Result;
                }
            }
        }

        //carry settings over from the previous musicbee version's user.config
        void UpgradeSettings()
        {
            try
            {
                if (!Properties.Settings.Default.settingsUpgraded)
                {
                    Properties.Settings.Default.Upgrade();
                    Properties.Settings.Default.settingsUpgraded = true;
                    Properties.Settings.Default.Save();
                }
            }
            catch
            {
                //keep defaults if the old settings can't be read
            }
        }

        void LoadPlusSettings()
        {
            Properties.Settings s = Properties.Settings.Default;
            serverUrl = String.IsNullOrWhiteSpace(s.serverUrl) ? defaultServerUrl : s.serverUrl.Trim();
            sendNowPlaying = s.sendNowPlaying;
            sendMbids = s.sendMbids;
            minTrackLengthSeconds = Clamp(s.minTrackLengthSeconds, 0, minTrackLengthMax);
            retryCount = Clamp(s.retryCount, retryCountMin, retryCountMax);
            requestTimeoutSeconds = Clamp(s.requestTimeoutSeconds, requestTimeoutMin, requestTimeoutMax);
            offlineCache = s.offlineCache;
            errorLog = s.errorLog;
            LoadPlayCountSettings();
            LoadLovedSettings();
        }

        static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        //server base url with exactly one trailing slash, blank means official listenbrainz
        static string BaseUrl(string url)
        {
            url = (url ?? "").Trim();
            if (url.Length == 0)
            {
                url = defaultServerUrl;
            }
            return url.TrimEnd('/') + "/";
        }

        string SubmitUrl()
        {
            return BaseUrl(serverUrl) + "submit-listens";
        }

        string ClientVersion()
        {
            return about.VersionMajor + "." + about.VersionMinor + "." + about.Revision;
        }

        //json fields identifying this client in each listen
        string SubmissionClientJson()
        {
            return "\"submission_client\": \"" + clientName + "\", \"submission_client_version\": \"" + ClientVersion() + "\"";
        }

        //true when the track is long enough to scrobble, or its length is unknown
        bool LongEnoughToScrobble()
        {
            return minTrackLengthSeconds <= 0 || duration_ms <= 0 || duration_ms >= minTrackLengthSeconds * 1000;
        }

        static bool IsValidServerUrl(string url, out string reason)
        {
            reason = null;
            url = (url ?? "").Trim();
            if (url.Length == 0)
            {
                return true;
            }
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                reason = "\"" + url + "\" isn't a full URL. Include the scheme, e.g. https://api.listenbrainz.org/1/";
                return false;
            }
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                reason = "The server URL must start with http:// or https://";
                return false;
            }
            return true;
        }

        float DpiScale(Control control)
        {
            try
            {
                using (Graphics g = control == null ? Graphics.FromHwnd(IntPtr.Zero) : control.CreateGraphics())
                {
                    return g.DpiY / 96f;
                }
            }
            catch
            {
                return 1f;
            }
        }

        Font PanelFont()
        {
            try
            {
                return mbApiInterface.Setting_GetDefaultFont() ?? Control.DefaultFont;
            }
            catch
            {
                return Control.DefaultFont;
            }
        }

        //colour of the skin's input controls, as used for upstream's token box
        Color SkinColour(ElementComponent component)
        {
            return Color.FromArgb(mbApiInterface.Setting_GetSkinElementColour(SkinElement.SkinInputControl,
                                                                             ElementState.ElementStateDefault,
                                                                             component));
        }

        void StyleInput(Control control)
        {
            control.BackColor = SkinColour(ElementComponent.ComponentBackground);
            control.ForeColor = SkinColour(ElementComponent.ComponentForeground);
            if (control is TextBox)
            {
                ((TextBox)control).BorderStyle = BorderStyle.FixedSingle;
            }
        }

        TextBox NewTextBox(string text, int width)
        {
            TextBox textBox = new TextBox();
            StyleInput(textBox);
            textBox.Width = width;
            textBox.Text = text;
            return textBox;
        }

        ComboBox NewComboBox(string[] items, int selectedIndex, Font font, int gap)
        {
            ComboBox comboBox = new ComboBox();
            comboBox.DropDownStyle = ComboBoxStyle.DropDownList;
            comboBox.FlatStyle = FlatStyle.Flat;
            StyleInput(comboBox);
            comboBox.Items.AddRange(items);
            comboBox.SelectedIndex = Clamp(selectedIndex, 0, items.Length - 1);
            int widest = items.Max(item => TextRenderer.MeasureText(item, font).Width);
            comboBox.Width = widest + SystemInformation.VerticalScrollBarWidth + gap * 2;
            return comboBox;
        }

        CheckBox NewCheckBox(string text, bool isChecked)
        {
            CheckBox checkBox = new CheckBox();
            checkBox.AutoSize = true;
            checkBox.Text = text;
            checkBox.Checked = isChecked;
            return checkBox;
        }

        //colour from the skin, or a system colour when musicbee doesn't give one
        Color DialogColour(SkinElement element, ElementComponent component, Color fallback)
        {
            try
            {
                Color colour = Color.FromArgb(mbApiInterface.Setting_GetSkinElementColour(element, ElementState.ElementStateDefault, component));
                return colour.A == 0 ? fallback : colour;
            }
            catch
            {
                return fallback;
            }
        }

        //the settings dialog, built when it's opened and styled with the skin's colours and font
        Form BuildConfigForm()
        {
            Font font = PanelFont();
            float scale = DpiScale(null);
            int gap = (int)(10 * scale);
            int pad = (int)Math.Ceiling(3 * scale);
            //wide enough for a listenbrainz token, narrow enough for a few digits, at any font size
            int wideWidth = Math.Max((int)(300 * scale), TextRenderer.MeasureText("00000000-0000-0000-0000-000000000000", font).Width + gap);
            int narrowWidth = Math.Max((int)(50 * scale), TextRenderer.MeasureText("00000", font).Width + gap);

            Form form = new Form();
            form.Font = font;
            form.Text = about.Name + " settings";
            form.AutoScaleMode = AutoScaleMode.None;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.CenterParent;
            form.Padding = new Padding(gap);
            form.BackColor = DialogColour(SkinElement.SkinInputPanel, ElementComponent.ComponentBackground, SystemColors.Control);
            form.ForeColor = DialogColour(SkinElement.SkinInputPanelLabel, ElementComponent.ComponentForeground, SystemColors.ControlText);

            serverUrlTextBox = NewTextBox(serverUrl, wideWidth);
            userTokenTextBox = NewTextBox(userToken, wideWidth);
            minTrackLengthTextBox = NewTextBox(minTrackLengthSeconds.ToString(), narrowWidth);
            retryCountTextBox = NewTextBox(retryCount.ToString(), narrowWidth);
            requestTimeoutTextBox = NewTextBox(requestTimeoutSeconds.ToString(), narrowWidth);
            sendNowPlayingCheckBox = NewCheckBox("Send \"now playing\" updates", sendNowPlaying);
            sendMbidsCheckBox = NewCheckBox("Send MusicBrainz IDs from file tags", sendMbids);
            offlineCacheCheckBox = NewCheckBox("Save failed scrobbles and re-send them at startup", offlineCache);
            errorLogCheckBox = NewCheckBox("Write failed submissions to error.log", errorLog);
            syncOnStartupCheckBox = NewCheckBox("Sync play counts from the server when MusicBee starts", syncPlayCountsOnStartup);
            syncModeComboBox = NewComboBox(new[] { "Only raise MusicBee's count", "Mirror the server's count" },
                                           playCountSyncMode, font, gap);
            duplicatesComboBox = NewComboBox(new[] { "Update the first copy", "Update all copies", "Skip them" },
                                             playCountDuplicates, font, gap);
            syncLovesOnStartupCheckBox = NewCheckBox("Sync loved tracks from the server when MusicBee starts", syncLovesOnStartup);
            sendLovesCheckBox = NewCheckBox("Send loves and unloves to the server as they happen", sendLoves);
            clearLovesCheckBox = NewCheckBox("When syncing, clear loves in MusicBee that the server doesn't have", clearLoves);

            //the test button matches the token box in height, measured with the form's font
            testButton = NewButton("Test");
            testButton.Font = font;
            testButton.Click += TestButton_Click;
            int inputHeight;
            using (TextBox probe = new TextBox())
            {
                probe.Font = font;
                probe.BorderStyle = BorderStyle.FixedSingle;
                inputHeight = probe.PreferredHeight;
            }
            Size buttonSize = testButton.PreferredSize;
            testButton.AutoSize = false;
            testButton.Size = new Size(buttonSize.Width + gap, inputHeight);

            TableLayoutPanel table = new TableLayoutPanel();
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnCount = 2;
            table.Margin = Padding.Empty;
            int row = 0;

            void AddSection(string title)
            {
                Label heading = new Label();
                heading.AutoSize = true;
                heading.Text = title;
                heading.Font = new Font(font, FontStyle.Bold);
                heading.Margin = new Padding(0, row == 0 ? 0 : gap, 0, pad);
                table.Controls.Add(heading, 0, row);
                table.SetColumnSpan(heading, 2);
                row++;
            }

            void AddRow(string label, params Control[] controls)
            {
                Label caption = new Label();
                caption.AutoSize = true;
                caption.Text = label;
                caption.Anchor = AnchorStyles.Left;
                caption.Margin = new Padding(0, pad, gap, pad);
                table.Controls.Add(caption, 0, row);

                FlowLayoutPanel flow = new FlowLayoutPanel();
                flow.AutoSize = true;
                flow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                flow.WrapContents = false;
                flow.Margin = new Padding(0, pad, 0, pad);
                foreach (Control control in controls)
                {
                    control.Anchor = AnchorStyles.Left;
                    control.Margin = new Padding(0, 0, gap, 0);
                    flow.Controls.Add(control);
                }
                table.Controls.Add(flow, 1, row);
                row++;
            }

            void AddWide(Control control)
            {
                control.Margin = new Padding(0, pad, 0, pad);
                table.Controls.Add(control, 0, row);
                table.SetColumnSpan(control, 2);
                row++;
            }

            AddSection("Server");
            AddRow("Server URL:", serverUrlTextBox);
            AddRow("User token:", userTokenTextBox, testButton);
            AddRow("Request timeout (s):", requestTimeoutTextBox);
            AddSection("Scrobbling");
            AddRow("Minimum track length (s):", minTrackLengthTextBox, NewHint("0 scrobbles every track"));
            AddRow("Retries:", retryCountTextBox);
            AddWide(sendNowPlayingCheckBox);
            AddWide(sendMbidsCheckBox);
            AddWide(offlineCacheCheckBox);
            AddWide(errorLogCheckBox);
            AddSection("Play counts");
            AddWide(syncOnStartupCheckBox);
            AddRow("When play counts differ:", syncModeComboBox);
            AddRow("Tracks in several albums:", duplicatesComboBox);
            AddSection("Loved tracks");
            Label lovedNote = NewHint("ListenBrainz only: Koito and other servers don't keep loved tracks.");
            AddWide(lovedNote);
            AddWide(syncLovesOnStartupCheckBox);
            AddWide(sendLovesCheckBox);
            AddWide(clearLovesCheckBox);
            AddRow("Version:", NewHint(ClientVersion()), NewProjectLink());

            //koito has no loved tracks, so the loved options do nothing with it
            EventHandler updateLoved = (sender, e) =>
            {
                bool available = KoitoRoot(BaseUrl(serverUrlTextBox.Text)) == null;
                syncLovesOnStartupCheckBox.Enabled = available;
                sendLovesCheckBox.Enabled = available;
                clearLovesCheckBox.Enabled = available;
            };
            serverUrlTextBox.TextChanged += updateLoved;
            updateLoved(null, EventArgs.Empty);

            Button okButton = NewButton("OK");
            Button cancelButton = NewButton("Cancel");
            okButton.Click += (sender, e) =>
            {
                if (SaveConfig())
                {
                    form.DialogResult = DialogResult.OK;
                }
            };
            cancelButton.DialogResult = DialogResult.Cancel;
            form.AcceptButton = okButton;
            form.CancelButton = cancelButton;

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Bottom;
            buttons.Padding = new Padding(0, gap, 0, 0);
            okButton.Margin = new Padding(gap, 0, 0, 0);
            cancelButton.Margin = Padding.Empty;
            buttons.Controls.Add(cancelButton);
            buttons.Controls.Add(okButton);

            //the settings scroll when they're taller than the screen, as they can be at large fonts
            Panel scroll = new Panel();
            scroll.AutoScroll = true;
            scroll.Dock = DockStyle.Fill;
            scroll.Controls.Add(table);
            form.Controls.Add(scroll);
            form.Controls.Add(buttons);

            //sized when the form loads and again once shown, measuring any earlier comes out a few pixels too small
            form.Load += (sender, e) => FitConfigForm(form, table, buttons);
            form.Shown += (sender, e) => FitConfigForm(form, table, buttons);
            return form;
        }

        //the form fits its settings, or the screen when they're taller
        void FitConfigForm(Form form, Control table, Control buttons)
        {
            table.PerformLayout();
            Size wanted = table.GetPreferredSize(Size.Empty);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int chrome = SystemInformation.CaptionHeight + SystemInformation.FrameBorderSize.Height * 2;
            int maxHeight = configMaxHeight > 0 ? configMaxHeight : area.Height * 9 / 10 - chrome;
            int height = wanted.Height + buttons.PreferredSize.Height + form.Padding.Vertical;
            int width = wanted.Width + form.Padding.Horizontal;
            if (height > maxHeight)
            {
                height = maxHeight;
                width += SystemInformation.VerticalScrollBarWidth;
            }
            form.ClientSize = new Size(Math.Min(width, area.Width * 9 / 10), height);
        }

        Button NewButton(string text)
        {
            Button button = new Button();
            button.Text = text;
            button.AutoSize = true;
            button.FlatStyle = FlatStyle.Flat;
            StyleInput(button);
            button.FlatAppearance.BorderColor = SkinColour(ElementComponent.ComponentBorder);
            return button;
        }

        //opens the settings dialog, it saves itself when OK is clicked
        void ShowConfigDialog()
        {
            using (Form form = BuildConfigForm())
            {
                form.ShowDialog();
            }
            serverUrlTextBox = null;
            userTokenTextBox = null;
            testButton = null;
        }

        //link to the github page, in the skin's text colour so it stays readable on dark skins
        LinkLabel NewProjectLink()
        {
            LinkLabel link = new LinkLabel();
            link.AutoSize = true;
            link.Text = projectUrl.Replace("https://", "");
            link.LinkBehavior = LinkBehavior.AlwaysUnderline;
            Color colour = SkinColour(ElementComponent.ComponentForeground);
            link.LinkColor = colour;
            link.ActiveLinkColor = colour;
            link.VisitedLinkColor = colour;
            link.LinkClicked += (sender, e) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(projectUrl);
                }
                catch
                {
                    //no default browser
                }
            };
            return link;
        }

        Label NewHint(string text)
        {
            Label hint = new Label();
            hint.AutoSize = true;
            hint.Text = text;
            return hint;
        }

        //validates the dialog, and stores and saves everything only when all of it is valid
        bool SaveConfig()
        {
            List<string> problems = new List<string>();

            string reason;
            string url = serverUrlTextBox.Text.Trim();
            if (!IsValidServerUrl(url, out reason))
            {
                problems.Add(reason);
            }
            int? minLength = ReadNumber(minTrackLengthTextBox, "Minimum track length", 0, minTrackLengthMax, problems);
            int? retries = ReadNumber(retryCountTextBox, "Retries", retryCountMin, retryCountMax, problems);
            int? timeout = ReadNumber(requestTimeoutTextBox, "Request timeout", requestTimeoutMin, requestTimeoutMax, problems);

            if (problems.Count > 0)
            {
                MessageBox.Show(String.Join(Environment.NewLine, problems), about.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            userToken = userTokenTextBox.Text.Trim();
            serverUrl = url.Length == 0 ? defaultServerUrl : url;
            minTrackLengthSeconds = minLength.Value;
            retryCount = retries.Value;
            requestTimeoutSeconds = timeout.Value;
            sendNowPlaying = sendNowPlayingCheckBox.Checked;
            sendMbids = sendMbidsCheckBox.Checked;
            offlineCache = offlineCacheCheckBox.Checked;
            errorLog = errorLogCheckBox.Checked;
            syncPlayCountsOnStartup = syncOnStartupCheckBox.Checked;
            playCountSyncMode = syncModeComboBox.SelectedIndex;
            playCountDuplicates = duplicatesComboBox.SelectedIndex;
            syncLovesOnStartup = syncLovesOnStartupCheckBox.Checked;
            sendLoves = sendLovesCheckBox.Checked;
            clearLoves = clearLovesCheckBox.Checked;

            Properties.Settings s = Properties.Settings.Default;
            s.userToken = userToken;
            s.serverUrl = serverUrl;
            s.sendNowPlaying = sendNowPlaying;
            s.sendMbids = sendMbids;
            s.minTrackLengthSeconds = minTrackLengthSeconds;
            s.retryCount = retryCount;
            s.requestTimeoutSeconds = requestTimeoutSeconds;
            s.offlineCache = offlineCache;
            s.errorLog = errorLog;
            s.syncPlayCountsOnStartup = syncPlayCountsOnStartup;
            s.playCountSyncMode = playCountSyncMode;
            s.playCountDuplicates = playCountDuplicates;
            s.syncLovesOnStartup = syncLovesOnStartup;
            s.sendLoves = sendLoves;
            s.clearLoves = clearLoves;
            s.Save();
            return true;
        }

        static int? ReadNumber(TextBox textBox, string name, int min, int max, List<string> problems)
        {
            int value;
            if (int.TryParse(textBox.Text.Trim(), out value) && value >= min && value <= max)
            {
                return value;
            }
            problems.Add(name + " must be a whole number from " + min + " to " + max + ".");
            return null;
        }

        //checks the token in the panel against the server in the panel, before saving
        void TestButton_Click(object sender, EventArgs e)
        {
            string reason;
            string url = serverUrlTextBox.Text;
            string token = userTokenTextBox.Text.Trim();
            if (!IsValidServerUrl(url, out reason))
            {
                MessageBox.Show(reason, about.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (token.Length == 0)
            {
                MessageBox.Show("Enter a user token first.", about.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int timeout;
            if (!int.TryParse(requestTimeoutTextBox.Text.Trim(), out timeout))
            {
                timeout = requestTimeoutSeconds;
            }
            timeout = Clamp(timeout, requestTimeoutMin, requestTimeoutMax);

            string baseUrl = BaseUrl(url);
            testButton.Enabled = false;
            Task.Run(() =>
            {
                return CheckToken(new ApiClient(token, timeout), baseUrl);
            }).ContinueWith(t =>
            {
                //the preferences window may have closed while waiting
                if (!testButton.IsDisposed)
                {
                    testButton.Enabled = true;
                }
                TokenCheck check = t.Result;
                string message;
                switch (check.Result)
                {
                    case TokenResult.Valid:
                        message = "The token is valid" + (String.IsNullOrEmpty(check.UserName) ? "" : " for user " + check.UserName) + ".";
                        break;
                    case TokenResult.Rejected:
                        message = "The server rejected the token (HTTP " + (int)check.Status + ").";
                        break;
                    case TokenResult.NotListenBrainz:
                        message = "The server answered HTTP " + (int)check.Status + " but that doesn't look like a ListenBrainz API. Check the server URL."
                                  + Environment.NewLine + baseUrl + "validate-token";
                        break;
                    default:
                        string hint = check.Error.IndexOf("trust", StringComparison.OrdinalIgnoreCase) >= 0
                                      || check.Error.IndexOf("certificate", StringComparison.OrdinalIgnoreCase) >= 0
                                      ? Environment.NewLine + Environment.NewLine + "If the server uses a private certificate authority, add its root certificate to Windows' Trusted Root Certification Authorities store."
                                      : "";
                        message = "Couldn't reach the server: " + check.Error + hint + Environment.NewLine + baseUrl + "validate-token";
                        break;
                }
                MessageBox.Show(message, about.Name, MessageBoxButtons.OK,
                                check.Result == TokenResult.Valid ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        enum TokenResult { Valid, Rejected, NotListenBrainz, Unreachable }

        class TokenCheck
        {
            public TokenResult Result;
            public HttpStatusCode Status;
            public string UserName;
            public string Error;
        }

        //asks the server's validate-token endpoint about the client's token, used by the test button and the play count sync
        static TokenCheck CheckToken(ApiClient client, string baseUrl)
        {
            TokenCheck check = new TokenCheck();
            try
            {
                string error;
                Dictionary<string, object> reply = GetJson(client, baseUrl + "validate-token", out check.Status, out error);
                //listenbrainz answers 200 with "valid": false, koito answers 401
                if ((int)check.Status == 401 || (int)check.Status == 403
                    || (reply != null && reply.ContainsKey("valid") && !Convert.ToBoolean(reply["valid"])))
                {
                    check.Result = TokenResult.Rejected;
                }
                else if (reply != null && reply.ContainsKey("valid"))
                {
                    check.Result = TokenResult.Valid;
                    check.UserName = JsonString(reply, "user_name");
                }
                else
                {
                    check.Result = TokenResult.NotListenBrainz;
                }
            }
            catch (Exception ex)
            {
                check.Result = TokenResult.Unreachable;
                check.Error = InnermostMessage(ex);
            }
            return check;
        }

        //the message of the exception that actually went wrong, under the task and http wrappers
        static string InnermostMessage(Exception ex)
        {
            while (ex.InnerException != null)
            {
                ex = ex.InnerException;
            }
            return ex is TaskCanceledException ? "the request timed out" : ex.Message;
        }
    }
}
