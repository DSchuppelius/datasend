namespace DataSend.UI {
    /// <summary>
    /// Kurzschreibweisen für die im Code aufgebauten Seiten: legen ein Control an, setzen die
    /// im App-Design üblichen Maße und hängen es in den Container.
    /// </summary>
    internal static class Ui {
        public static readonly Font BaseFont = new Font("Segoe UI", 9F);
        public static readonly Font PageTitleFont = new Font("Segoe UI Semibold", 13F);
        public static readonly Font HeroFont = new Font("Segoe UI Semibold", 24F);
        public static readonly Font HeaderFont = new Font("Segoe UI Semibold", 10F);
        public static readonly Font SubtitleFont = new Font("Segoe UI", 9.5F);

        public const AnchorStyles AnchorTop = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        public const AnchorStyles AnchorAll = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        public const AnchorStyles AnchorBottom = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

        /// <summary>Beschriftung; ohne Breite passt sie sich dem Text an.</summary>
        public static Label Label(Control parent, string text, int x, int y, int width = 0, bool subtle = false) {
            var label = new Label {
                Text = text,
                UseMnemonic = false,
                Location = new Point(x, y),
                AutoSize = width <= 0,
                AutoEllipsis = width > 0,
                Tag = subtle ? "subtle" : null
            };
            if (width > 0) {
                label.Size = new Size(width, 18);
            }
            parent.Controls.Add(label);
            return label;
        }

        /// <summary>Seitenüberschrift mit Unterzeile, wie auf allen Seiten außer der Übersicht.</summary>
        public static void PageHeader(Control parent, string title, string subtitle) {
            var titleLabel = Label(parent, title, 20, 16, parent.Width - 40);
            titleLabel.Font = PageTitleFont;
            titleLabel.Height = 28;
            titleLabel.Anchor = AnchorTop;

            var subtitleLabel = Label(parent, subtitle, 21, 46, parent.Width - 42, subtle: true);
            subtitleLabel.Font = SubtitleFont;
            subtitleLabel.Height = 20;
            subtitleLabel.Anchor = AnchorTop;
        }

        public static ThemedTextBox TextBox(Control parent, int x, int y, int width) {
            var box = new ThemedTextBox { Location = new Point(x, y), Size = new Size(width, 23) };
            parent.Controls.Add(box);
            return box;
        }

        public static ThemedTextBox MultiLine(Control parent, int x, int y, int width, int height) {
            var box = new ThemedTextBox {
                Location = new Point(x, y),
                Size = new Size(width, height),
                Multiline = true,
                AcceptsReturn = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Vertical
            };
            parent.Controls.Add(box);
            return box;
        }

        public static ThemedCheckBox Check(Control parent, string text, int x, int y) {
            var box = new ThemedCheckBox { Text = text, Location = new Point(x, y), AutoSize = true };
            parent.Controls.Add(box);
            return box;
        }

        public static ThemedComboBox Combo(Control parent, int x, int y, int width, params string[] items) {
            var combo = new ThemedComboBox {
                Location = new Point(x, y),
                Width = width,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            combo.Items.AddRange(items);
            if (items.Length > 0) {
                combo.SelectedIndex = 0;
            }
            parent.Controls.Add(combo);
            return combo;
        }

        public static ThemedNumericUpDown Number(Control parent, int x, int y, int width, int minimum, int maximum, int value) {
            var number = new ThemedNumericUpDown {
                Location = new Point(x, y),
                Width = width,
                Minimum = minimum,
                Maximum = maximum,
                Value = Math.Max(minimum, Math.Min(maximum, value))
            };
            parent.Controls.Add(number);
            return number;
        }

        public static ThemedButton Button(Control? parent, string text, int width, ButtonKind kind = ButtonKind.Secondary, IconKind icon = IconKind.None) {
            var button = new ThemedButton {
                Text = text,
                Kind = kind,
                Icon = icon,
                Size = new Size(width, 32),
                Margin = new Padding(0, 0, 10, 0)
            };
            parent?.Controls.Add(button);
            return button;
        }

        /// <summary>Setzt den Wert eines Zahlenfelds, ohne an dessen Grenzen zu scheitern.</summary>
        public static void SetValue(NumericUpDown number, int value) {
            number.Value = Math.Max(number.Minimum, Math.Min(number.Maximum, value));
        }

        /// <summary>Tabelle in einer Karte mit Titel, die die Karte ausfüllt.</summary>
        public static ThemedListView ListInCard(CardPanel card, params (string Text, int Width, HorizontalAlignment Align)[] columns) {
            int top = card.Title.Length > 0 ? 40 : 8;
            var list = new ThemedListView {
                Location = new Point(20, top),
                Size = new Size(card.Width - 37, card.Height - top - 8),
                Anchor = AnchorAll,
                StatusColumn = 0
            };
            foreach (var column in columns) {
                list.Columns.Add(new ColumnHeader { Text = column.Text, Width = column.Width, TextAlign = column.Align });
            }
            card.Controls.Add(list);
            return list;
        }
    }
}
