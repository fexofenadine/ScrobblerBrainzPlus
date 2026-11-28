using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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

        //config panel controls
        TextBox serverUrlTextBox;
        TextBox minTrackLengthTextBox;
        TextBox retryCountTextBox;
        TextBox requestTimeoutTextBox;
        CheckBox sendNowPlayingCheckBox;
        CheckBox sendMbidsCheckBox;
        CheckBox offlineCacheCheckBox;
        CheckBox errorLogCheckBox;
        CheckBox syncOnStartupCheckBox;
        ComboBox syncModeComboBox;
        ComboBox duplicatesComboBox;
        Button testButton;

        const int configRowCount = 13;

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

        //row height from the textbox height for the given font plus a dpi scaled gap
        int ConfigRowHeight(Font font, float scale)
        {
            using (TextBox probe = new TextBox())
            {
                probe.Font = font;
                probe.BorderStyle = BorderStyle.FixedSingle;
                return Math.Max(probe.PreferredHeight, font.Height + 8) + (int)Math.Ceiling(6 * scale);
            }
        }

        int ConfigPanelHeight()
        {
            return ConfigRowHeight(PanelFont(), DpiScale(null)) * configRowCount;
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

        void BuildConfigPanel(Panel configPanel)
        {
            float scale = DpiScale(configPanel);
            int rowHeight = ConfigRowHeight(configPanel.Font, scale);
            int gap = (int)(10 * scale);
            //wide enough for a listenbrainz token, narrow enough for a few digits, at any font size
            int wideWidth = Math.Max((int)(300 * scale), TextRenderer.MeasureText("00000000-0000-0000-0000-000000000000", configPanel.Font).Width + gap);
            int narrowWidth = Math.Max((int)(50 * scale), TextRenderer.MeasureText("00000", configPanel.Font).Width + gap);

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
                                           playCountSyncMode, configPanel.Font, gap);
            duplicatesComboBox = NewComboBox(new[] { "Update the first copy", "Update all copies", "Skip them" },
                                             playCountDuplicates, configPanel.Font, gap);

            testButton = new Button();
            testButton.Text = "Test";
            testButton.AutoSize = true;
            testButton.FlatStyle = FlatStyle.Flat;
            StyleInput(testButton);
            testButton.FlatAppearance.BorderColor = SkinColour(ElementComponent.ComponentBorder);
            testButton.Click += TestButton_Click;

            //each row is a label (or null) and its controls, laid out left to right
            List<KeyValuePair<string, Control[]>> rows = new List<KeyValuePair<string, Control[]>>
            {
                new KeyValuePair<string, Control[]>("Server URL:", new Control[] { serverUrlTextBox }),
                new KeyValuePair<string, Control[]>("User token:", new Control[] { userTokenTextBox, testButton }),
                new KeyValuePair<string, Control[]>("Minimum track length (s):", new Control[] { minTrackLengthTextBox, NewHint("0 scrobbles every track") }),
                new KeyValuePair<string, Control[]>("Retries:", new Control[] { retryCountTextBox }),
                new KeyValuePair<string, Control[]>("Request timeout (s):", new Control[] { requestTimeoutTextBox }),
                new KeyValuePair<string, Control[]>(null, new Control[] { sendNowPlayingCheckBox }),
                new KeyValuePair<string, Control[]>(null, new Control[] { sendMbidsCheckBox }),
                new KeyValuePair<string, Control[]>(null, new Control[] { offlineCacheCheckBox }),
                new KeyValuePair<string, Control[]>(null, new Control[] { errorLogCheckBox }),
                new KeyValuePair<string, Control[]>(null, new Control[] { syncOnStartupCheckBox }),
                new KeyValuePair<string, Control[]>("When play counts differ:", new Control[] { syncModeComboBox }),
                new KeyValuePair<string, Control[]>("Tracks in several albums:", new Control[] { duplicatesComboBox }),
                new KeyValuePair<string, Control[]>("Version:", new Control[] { NewHint(ClientVersion()), NewProjectLink() }),
            };

            //add everything first so labels pick up the panel font before measuring
            List<Label> labels = new List<Label>();
            foreach (KeyValuePair<string, Control[]> row in rows)
            {
                Label label = new Label();
                label.AutoSize = true;
                label.Text = row.Key ?? "";
                labels.Add(label);
                configPanel.Controls.Add(label);
                configPanel.Controls.AddRange(row.Value);
            }

            int inputLeft = 0;
            foreach (Label label in labels)
            {
                inputLeft = Math.Max(inputLeft, label.PreferredWidth);
            }
            inputLeft += gap;

            for (int i = 0; i < rows.Count; i++)
            {
                int top = i * rowHeight;
                int inputHeight = userTokenTextBox.Height;
                labels[i].Location = new Point(0, top + (inputHeight - labels[i].PreferredHeight) / 2);
                int left = inputLeft;
                foreach (Control control in rows[i].Value)
                {
                    int height = control is TextBox ? control.Height : control.PreferredSize.Height;
                    if (control == testButton)
                    {
                        testButton.AutoSize = false;
                        testButton.Height = inputHeight;
                        testButton.Width = testButton.PreferredSize.Width + gap;
                        height = inputHeight;
                    }
                    control.Location = new Point(left, top + (inputHeight - height) / 2);
                    left += control.Width + gap;
                }
            }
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

        //read, validate and store the panel values, keeping old values for anything invalid
        void SavePlusSettings()
        {
            if (serverUrlTextBox == null)
            {
                return;
            }

            List<string> problems = new List<string>();

            string reason;
            string url = serverUrlTextBox.Text.Trim();
            if (IsValidServerUrl(url, out reason))
            {
                serverUrl = url.Length == 0 ? defaultServerUrl : url;
            }
            else
            {
                problems.Add(reason);
            }
            serverUrlTextBox.Text = serverUrl;

            minTrackLengthSeconds = ReadNumber(minTrackLengthTextBox, "Minimum track length", 0, minTrackLengthMax, minTrackLengthSeconds, problems);
            retryCount = ReadNumber(retryCountTextBox, "Retries", retryCountMin, retryCountMax, retryCount, problems);
            requestTimeoutSeconds = ReadNumber(requestTimeoutTextBox, "Request timeout", requestTimeoutMin, requestTimeoutMax, requestTimeoutSeconds, problems);
            sendNowPlaying = sendNowPlayingCheckBox.Checked;
            sendMbids = sendMbidsCheckBox.Checked;
            offlineCache = offlineCacheCheckBox.Checked;
            errorLog = errorLogCheckBox.Checked;
            syncPlayCountsOnStartup = syncOnStartupCheckBox.Checked;
            playCountSyncMode = syncModeComboBox.SelectedIndex;
            playCountDuplicates = duplicatesComboBox.SelectedIndex;

            Properties.Settings s = Properties.Settings.Default;
            s.syncPlayCountsOnStartup = syncPlayCountsOnStartup;
            s.playCountSyncMode = playCountSyncMode;
            s.playCountDuplicates = playCountDuplicates;
            s.serverUrl = serverUrl;
            s.sendNowPlaying = sendNowPlaying;
            s.sendMbids = sendMbids;
            s.minTrackLengthSeconds = minTrackLengthSeconds;
            s.retryCount = retryCount;
            s.requestTimeoutSeconds = requestTimeoutSeconds;
            s.offlineCache = offlineCache;
            s.errorLog = errorLog;

            if (problems.Count > 0)
            {
                MessageBox.Show(String.Join(Environment.NewLine, problems) + Environment.NewLine + Environment.NewLine
                                + "The previous value was kept for each of these.",
                                about.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        static int ReadNumber(TextBox textBox, string name, int min, int max, int previous, List<string> problems)
        {
            int value;
            if (int.TryParse(textBox.Text.Trim(), out value) && value >= min && value <= max)
            {
                textBox.Text = value.ToString();
                return value;
            }
            problems.Add(name + " must be a whole number from " + min + " to " + max + ".");
            textBox.Text = previous.ToString();
            return previous;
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
                using (HttpClient client = NewClient(token, timeout))
                {
                    return CheckToken(client, baseUrl);
                }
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

        static HttpClient NewClient(string token, int timeoutSeconds)
        {
            HttpClient client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", token);
            return client;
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
        static TokenCheck CheckToken(HttpClient client, string baseUrl)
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
