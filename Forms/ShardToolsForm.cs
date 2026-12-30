using RedisHelper.Entities;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RedisHelper
{
    internal class ShardToolsForm : Form
    {
        private readonly RedisService redisService;
        private List<ShardInfo> shards = new List<ShardInfo>();

        private DataGridView shardsGrid;
        private TextBox probeTextBox;
        private Label probeResultLabel;
        private TextBox prefixTextBox;
        private NumericUpDown keysPerShardInput;
        private TextBox ttlTextBox;
        private Label statusLabel;
        private DataGridView testKeysGrid;

        public ShardToolsForm(RedisService redisService, string defaultPrefix)
        {
            this.redisService = redisService;

            buildLayout(defaultPrefix);
            Shown += (s, e) => refreshShards();
        }

        private void buildLayout(string defaultPrefix)
        {
            Text = "Shard Tools";
            Font = Theme.Base;
            BackColor = Theme.Background;
            ClientSize = new Size(1000, 720);
            MinimumSize = new Size(1016, 759);
            StartPosition = FormStartPosition.CenterParent;

            // Shard map
            Controls.Add(createHeader("Shard map", 16, 12));
            var refreshButton = createButton("REFRESH", 16, 40, 100, Theme.SecondaryButtonBackground, Theme.SecondaryButtonHover, Theme.SecondaryButtonText);
            refreshButton.Click += (s, e) => refreshShards();
            Controls.Add(refreshButton);

            shardsGrid = createGrid(16, 76, 968, 150);
            shardsGrid.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            shardsGrid.Columns.Add("colShard", "Shard");
            shardsGrid.Columns.Add("colNode", "Node ID");
            shardsGrid.Columns.Add("colSlots", "Slots");
            shardsGrid.Columns.Add("colSlotCount", "Slot count");
            shardsGrid.Columns.Add("colKeys", "Keys");
            shardsGrid.Columns["colShard"].FillWeight = 30;
            shardsGrid.Columns["colNode"].FillWeight = 30;
            shardsGrid.Columns["colSlots"].FillWeight = 20;
            shardsGrid.Columns["colSlotCount"].FillWeight = 10;
            shardsGrid.Columns["colKeys"].FillWeight = 10;
            Controls.Add(shardsGrid);

            // Shard calculator
            Controls.Add(createHeader("Shard calculator", 16, 240));
            Controls.Add(new Label
            {
                AutoSize = true,
                Font = Theme.Muted,
                ForeColor = Theme.TextMuted,
                Location = new Point(16, 266),
                Text = "Type a key to see which shard it will be stored on. Nothing is read from or written to Redis, so the key doesn't need to exist."
            });
            Controls.Add(new Label
            {
                AutoSize = true,
                Font = Theme.Muted,
                ForeColor = Theme.TextMuted,
                Location = new Point(16, 284),
                Text = "Enter the full key, including any partition key and delimiter. If the key has a {hash tag}, only the tag is hashed, so keys sharing a tag share a shard."
            });
            Controls.Add(createCaption("KEY", 16, 312));

            probeTextBox = createTextBox(16, 328, 420);
            probeTextBox.TextChanged += (s, e) => updateProbe();
            Controls.Add(probeTextBox);

            probeResultLabel = new Label
            {
                AutoSize = true,
                Font = Theme.Base,
                ForeColor = Theme.TextPrimary,
                Location = new Point(448, 331)
            };
            Controls.Add(probeResultLabel);

            // Create test keys
            Controls.Add(createHeader("Create test keys on every shard", 16, 360));
            Controls.Add(createCaption("PREFIX", 16, 392));
            Controls.Add(createCaption("KEYS PER SHARD", 332, 392));
            Controls.Add(createCaption("TTL SECONDS (BLANK = NONE)", 448, 392));

            prefixTextBox = createTextBox(16, 410, 300);
            prefixTextBox.Text = defaultPrefix;
            Controls.Add(prefixTextBox);

            keysPerShardInput = new NumericUpDown
            {
                Font = Theme.Base,
                Location = new Point(332, 410),
                Size = new Size(100, 24),
                Minimum = 1,
                Maximum = 1000,
                Value = 5
            };
            Controls.Add(keysPerShardInput);

            ttlTextBox = createTextBox(448, 410, 160);
            ttlTextBox.Text = "30";
            Controls.Add(ttlTextBox);

            var createKeysButton = createButton("CREATE", 624, 406, 100, Theme.SecondaryButtonBackground, Theme.SecondaryButtonHover, Theme.SecondaryButtonText);
            createKeysButton.Click += (s, e) => createTestKeys();
            Controls.Add(createKeysButton);

            var deleteKeysButton = createButton("DELETE TEST KEYS", 732, 406, 160, Theme.DangerButtonBackground, Theme.DangerButtonHover, Theme.Danger);
            deleteKeysButton.Click += (s, e) => deleteTestKeys();
            Controls.Add(deleteKeysButton);

            statusLabel = new Label
            {
                AutoSize = true,
                Font = Theme.Muted,
                ForeColor = Theme.TextMuted,
                Location = new Point(16, 444)
            };
            Controls.Add(statusLabel);

            testKeysGrid = createGrid(16, 472, 968, 232);
            testKeysGrid.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            testKeysGrid.Columns.Add("colKey", "Key");
            testKeysGrid.Columns.Add("colSlot", "Slot");
            testKeysGrid.Columns.Add("colShard", "Shard");
            testKeysGrid.Columns["colKey"].FillWeight = 55;
            testKeysGrid.Columns["colSlot"].FillWeight = 10;
            testKeysGrid.Columns["colShard"].FillWeight = 35;
            Controls.Add(testKeysGrid);
        }

        private void refreshShards()
        {
            run(() =>
            {
                shards = redisService.GetShards();
                refreshShardGridOnly();

                showStatus($"{shards.Count} shard(s) found.", false);
                updateProbe();
            });
        }

        private void updateProbe()
        {
            var key = probeTextBox.Text;

            if (string.IsNullOrEmpty(key))
            {
                probeResultLabel.Text = "";
                return;
            }

            try
            {
                var slot = redisService.GetHashSlot(key);
                var shard = shards.FirstOrDefault(s => s.OwnsSlot(slot));
                var hashed = RedisService.GetHashedPortion(key);
                var hashedText = hashed == key ? "whole key" : $"hash tag \"{hashed}\"";

                probeResultLabel.ForeColor = Theme.TextPrimary;
                probeResultLabel.Text = $"Hashed: {hashedText}   Slot: {slot}   Shard: {(shard != null ? shard.Endpoint : "unknown (refresh shard map)")}";
            }
            catch (Exception ex)
            {
                probeResultLabel.ForeColor = Theme.Danger;
                probeResultLabel.Text = ex.Message;
            }
        }

        private void createTestKeys()
        {
            run(() =>
            {
                TimeSpan? ttl = null;

                if (!string.IsNullOrWhiteSpace(ttlTextBox.Text))
                {
                    int seconds;

                    if (!int.TryParse(ttlTextBox.Text, out seconds) || seconds <= 0)
                    {
                        throw new Exception("TTL must be a positive number of seconds.");
                    }

                    ttl = TimeSpan.FromSeconds(seconds);
                }

                var keys = redisService.CreateShardTestKeys(prefixTextBox.Text.Trim(), (int)keysPerShardInput.Value, ttl);

                testKeysGrid.Rows.Clear();
                foreach (var key in keys)
                {
                    testKeysGrid.Rows.Add(key.Key, key.Slot, key.Shard.Endpoint);
                }

                var summary = string.Join(", ", keys.GroupBy(k => k.Shard.Endpoint).Select(g => $"{g.Key}: {g.Count()}"));
                showStatus($"Created {keys.Count} keys{(ttl.HasValue ? $" (TTL {ttl.Value.TotalSeconds}s)" : "")}. {summary}", false);

                shards = redisService.GetShards();
                refreshShardGridOnly();
            });
        }

        private void deleteTestKeys()
        {
            var prefix = prefixTextBox.Text.Trim();
            var confirm = MessageBox.Show(
                $"Delete every key starting with \"{prefix}\" on all shards?",
                "Delete test keys",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning);

            if (confirm != DialogResult.OK)
            {
                return;
            }

            run(() =>
            {
                var deleted = redisService.DeleteShardTestKeys(prefix);

                testKeysGrid.Rows.Clear();
                showStatus($"Deleted {deleted} keys.", false);

                shards = redisService.GetShards();
                refreshShardGridOnly();
            });
        }

        private void refreshShardGridOnly()
        {
            shardsGrid.Rows.Clear();
            foreach (var shard in shards)
            {
                shardsGrid.Rows.Add(shard.Endpoint, shard.NodeId, shard.SlotRangesText, shard.SlotCount, shard.KeyCount);
            }
        }

        private void run(Action action)
        {
            var previousCursor = Cursor;
            Cursor = Cursors.WaitCursor;

            try
            {
                action();
            }
            catch (Exception ex)
            {
                showStatus(ex.Message, true);
            }
            finally
            {
                Cursor = previousCursor;
            }
        }

        private void showStatus(string message, bool isError)
        {
            statusLabel.ForeColor = isError ? Theme.Danger : Theme.TextMuted;
            statusLabel.Text = message;
        }

        #region Control helpers

        private static Label createHeader(string text, int x, int y)
        {
            return new Label
            {
                AutoSize = true,
                Font = Theme.CardHeader,
                ForeColor = Theme.TextPrimary,
                Location = new Point(x, y),
                Text = text
            };
        }

        private static Label createCaption(string text, int x, int y)
        {
            return new Label
            {
                AutoSize = true,
                Font = Theme.Caption,
                ForeColor = Theme.TextMuted,
                Location = new Point(x, y),
                Text = text
            };
        }

        private static TextBox createTextBox(int x, int y, int width)
        {
            return new TextBox
            {
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.Base,
                Location = new Point(x, y),
                Size = new Size(width, 24)
            };
        }

        private Button createButton(string text, int x, int y, int width, Color background, Color hover, Color foreground)
        {
            var button = new Button
            {
                BackColor = background,
                FlatStyle = FlatStyle.Flat,
                Font = Theme.BaseBold,
                ForeColor = foreground,
                Location = new Point(x, y),
                Size = new Size(width, 30),
                Text = text,
                UseVisualStyleBackColor = false
            };

            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = hover;

            return button;
        }

        private static DataGridView createGrid(int x, int y, int width, int height)
        {
            var grid = new DataGridView
            {
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                EnableHeadersVisualStyles = false,
                Font = Theme.Base,
                GridColor = Theme.CardBorder,
                Location = new Point(x, y),
                MultiSelect = false,
                ReadOnly = true,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                Size = new Size(width, height)
            };

            grid.RowTemplate.Height = 26;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Theme.GridAltRow;
            grid.DefaultCellStyle.SelectionBackColor = Theme.GridSelected;
            grid.DefaultCellStyle.SelectionForeColor = Theme.TextPrimary;
            grid.ColumnHeadersDefaultCellStyle.Font = Theme.BaseBold;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.CardBackground;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextMuted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.CardBackground;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.TextMuted;

            return grid;
        }

        #endregion
    }
}
