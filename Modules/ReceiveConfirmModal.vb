Imports System.Drawing
Imports System.Windows.Forms
Imports MySql.Data.MySqlClient

' =============================================================================
'  ReceiveConfirmModal — the attestation step in front of a goods receipt.
'
'  WHY THIS EXISTS
'  ---------------
'  Receiving goods is the moment the store takes ownership: stock movements are
'  written, the PO flips to Received, and the payable becomes real money owed.
'  Before this dialog, pressing "Save Receipt" did all of that immediately, and
'  the only trace of who did it was stock_movements.user_id — whoever happened
'  to be signed in.
'
'  That is not an attestation. It does not record that a person actually looked
'  at the delivery, it does not say the goods were sound, and a terminal left
'  signed in at the dock could accept a delivery under someone else's name.
'
'  TWO PHASES, ONE DIALOG
'  ----------------------
'  Goods arrive in two steps, and each needs its own named officer:
'
'    PHASE_RECEIVE   Procurement → Receive PO. Goods accepted from the supplier
'                    at the dock. Ownership transfers, the payable becomes real.
'    PHASE_PUTAWAY   Inventory → Put Away. Goods moved dock → shelf. This is the
'                    only place products.stock_qty actually increases.
'
'  They are the same question asked twice — who handled these goods, were they
'  sound, do they certify it — so they share one dialog rather than two that
'  would drift apart. The phase changes only the wording: the title, the
'  certification sentence, the name hint and the confirm button. Everything
'  structural (validation, password check, chrome, persistence) is common.
'
'  WHAT IT ASKS FOR
'  ----------------
'    * Receiver name   — who physically checked the goods. Defaults to the
'                        signed-in user's name but is editable, because the
'                        person at the dock is often a warehouse hand working
'                        on the account of whoever opened the till.
'    * Condition       — Good, or Discrepancy. Choosing Discrepancy makes
'                        remarks mandatory: "something was wrong" with no
'                        detail is not a usable record.
'    * Certification   — an explicit tick. It is the sentence the receiver is
'                        put on record as asserting, so it is worded as a
'                        statement rather than a label.
'    * Password        — the signed-in user's own password, re-entered.
'
'  WHY THE PASSWORD
'  ----------------
'  The name field alone can be typed by anyone. Re-entering the password proves
'  the person committing the receipt is really the account holder, so the
'  attestation is bound to an authenticated identity rather than an ambient
'  session. It is verified with AccountRequests.VerifyCurrentPassword, which
'  fails CLOSED — a database error is a refusal, never a way past the check.
'
'  Modelled on ChangePasswordModal: same card, same field chrome, same button
'  treatment, so it reads as part of the same application.
' =============================================================================
Public Module ReceiveConfirmModal

    Private Const CARD_W As Integer = 470

    ' The two moments goods can be attested for. These strings are the values
    ' stored in goods_receipts.phase, so they must match the ENUM exactly.
    Public Const PHASE_RECEIVE As String = "receive"
    Public Const PHASE_PUTAWAY As String = "putaway"

    ''' <summary>
    ''' What the officer attested to. Returned by Prompt so the caller can
    ''' store it alongside the stock movements it writes.
    ''' </summary>
    Public Class Attestation
        Public ReceiverName As String
        Public ConditionNote As String   ' "Good" | "Discrepancy"
        Public Remarks As String
        Public Phase As String           ' PHASE_RECEIVE | PHASE_PUTAWAY
    End Class

    ''' <summary>
    ''' The four strings that differ between the two phases. Kept in one place
    ''' so the dialog body stays phase-agnostic and the wording for a phase can
    ''' be read at a glance instead of being hunted through the layout code.
    ''' </summary>
    Private Class PhaseWords
        Public Title As String
        Public NameLabel As String
        Public NameHint As String
        Public Certification As String
        Public ConfirmButton As String
    End Class

    Private Function WordsFor(phase As String) As PhaseWords
        If String.Equals(phase, PHASE_PUTAWAY, StringComparison.OrdinalIgnoreCase) Then
            Return New PhaseWords With {
                .Title = "Confirm stock-in",
                .NameLabel = "Stocked in by",
                .NameHint = "The person who physically moved these goods to the shelf.",
                .Certification = "I certify that I moved these goods to the shelf and that" &
                                 Environment.NewLine &
                                 "the quantities above are what was actually stocked in.",
                .ConfirmButton = "Confirm stock-in"
            }
        End If

        Return New PhaseWords With {
            .Title = "Confirm goods receipt",
            .NameLabel = "Received by",
            .NameHint = "The person who physically checked this delivery.",
            .Certification = "I certify that I inspected these goods and that the quantities" &
                             Environment.NewLine & "above are what was actually delivered.",
            .ConfirmButton = "Confirm receipt"
        }
    End Function

    ' =========================================================================
    '  Ask the receiver to confirm. Returns Nothing when they backed out, in
    '  which case the caller must not write anything.
    ' =========================================================================
    Public Function Prompt(poNo As String, supplierName As String,
                           lineCount As Integer, totalUnits As Integer,
                           Optional phase As String = PHASE_RECEIVE,
                           Optional summaryLine As String = Nothing,
                           Optional presetRemarks As String = Nothing) As Attestation

        Dim result As Attestation = Nothing
        Dim w As PhaseWords = WordsFor(phase)
        Dim isPutAway As Boolean =
            String.Equals(phase, PHASE_PUTAWAY, StringComparison.OrdinalIgnoreCase)

        Dim dlg As New DialogShell(w.Title, CARD_W, Tone.Brand, If(isPutAway, Icons.Box, Icons.Truck))
        Dim f As Form = dlg.Form
        Dim bw As Integer = dlg.BodyWidth

        ' A summary tile rather than a sentence: the receiver is checking these
        ' three facts against the delivery in front of them, so they need to be
        ' scannable, not buried in prose.
        Dim summary As New Panel With {
            .Location = New Point(0, 0),
            .Size = New Size(bw, 58),
            .BackColor = Theme.N0
        }
        AddHandler summary.Paint,
            Sub(s As Object, e As PaintEventArgs)
                Surface.HighQuality(e.Graphics)
                Dim rc As New Rectangle(0, 0, summary.Width - 1, summary.Height - 1)
                Surface.Fill(e.Graphics, rc, Theme.RadiusMd, Theme.N50)
                Surface.Stroke(e.Graphics, rc, Theme.RadiusMd, Theme.N150)
            End Sub

        Dim lblPo As New Label With {
            .Text = poNo,
            .Font = Theme.Semibold(11.0F),
            .ForeColor = Theme.N900, .AutoSize = True,
            .Location = New Point(14, 9), .BackColor = Theme.Clear, .UseMnemonic = False
        }
        Dim lblPoSub As New Label With {
            .Text = If(String.IsNullOrWhiteSpace(summaryLine),
                       supplierName & "   " & ChrW(8226) & "   " &
                       lineCount & If(lineCount = 1, " item", " items") & "   " & ChrW(8226) & "   " &
                       totalUnits & If(totalUnits = 1, " unit", " units"),
                       summaryLine),
            .Font = Theme.FontSmall,
            .ForeColor = Theme.N600, .AutoSize = True,
            .Location = New Point(14, 32), .BackColor = Theme.Clear, .UseMnemonic = False
        }
        summary.Controls.AddRange({lblPo, lblPoSub})

        ' ── Receiver name ─────────────────────────────────────────────────────
        Dim txtWho As New AppTextBox With {
            .Label = w.NameLabel, .Helper = w.NameHint,
            .Location = New Point(0, summary.Bottom + Theme.S3), .Width = bw}
        txtWho.Text = If(String.IsNullOrWhiteSpace(Session.CurrentFullName),
                         "", Session.CurrentFullName.Trim())

        ' ── Condition ─────────────────────────────────────────────────────────
        Dim lblCond As Label = DialogShell.FieldLabel("Condition of goods", 0, txtWho.Bottom + Theme.S1)
        Dim rbGood As New AppRadio With {
            .Text = "Complete and in good condition",
            .Width = bw, .Location = New Point(0, lblCond.Bottom + 4),
            .Checked = True
        }
        Dim rbBad As New AppRadio With {
            .Text = "Received with a discrepancy",
            .Width = bw, .Location = New Point(0, rbGood.Bottom + 2)
        }
        ' Parented before any preset below, so ticking one clears the other.
        dlg.Body.Controls.AddRange({rbGood, rbBad})

        ' ── Remarks ───────────────────────────────────────────────────────────
        Dim txtRem As New AppTextBox With {
            .Label = "Remarks", .Location = New Point(0, rbBad.Bottom + Theme.S3), .Width = bw}
        Dim lblRemHint As New Label With {
            .Text = "Optional.",
            .Font = Theme.FontSmall,
            .ForeColor = Theme.N500, .AutoSize = False, .Size = New Size(bw, 18),
            .Location = New Point(0, txtRem.Bottom - 20),
            .BackColor = Theme.Clear, .UseMnemonic = False
        }

        ' Picking "discrepancy" turns remarks into the required field it has to
        ' be — the whole value of the flag is the detail that follows it.
        Dim SyncRemarks As Action =
            Sub()
                If rbBad.Checked Then
                    txtRem.Label = "Remarks *"
                    lblRemHint.Text = "Required — say what was short, damaged or wrong."
                    lblRemHint.ForeColor = Theme.WarningText
                Else
                    txtRem.Label = "Remarks"
                    lblRemHint.Text = "Optional."
                    lblRemHint.ForeColor = Theme.N500
                End If
            End Sub
        AddHandler rbGood.CheckedChanged, Sub() SyncRemarks()
        AddHandler rbBad.CheckedChanged, Sub() SyncRemarks()

        ' Problems already marked on the item lines (defective / missing) mean
        ' the delivery was not complete and good: start on "discrepancy", with
        ' the remarks pre-filled from those lines. The receiver can add to it.
        If Not String.IsNullOrWhiteSpace(presetRemarks) Then
            rbBad.Checked = True
            txtRem.Text = If(presetRemarks.Length > 500, presetRemarks.Substring(0, 500), presetRemarks)
            SyncRemarks()
        End If

        ' ── Certification ─────────────────────────────────────────────────────
        ' The tick box draws one line, so the two-line sentence sits beside it.
        Dim chkCert As New AppCheckBox With {
            .Text = "", .AccessibleName = w.Certification,
            .Size = New Size(22, 24),
            .Location = New Point(0, lblRemHint.Bottom + Theme.S3)
        }
        Dim lblCert As New Label With {
            .Text = w.Certification, .Font = Theme.FontBody, .ForeColor = Theme.N900,
            .AutoSize = False, .Size = New Size(bw - 28, 38),
            .Location = New Point(28, chkCert.Top + 3), .BackColor = Theme.Clear,
            .Cursor = Cursors.Hand, .UseMnemonic = False
        }
        AddHandler lblCert.Click, Sub() chkCert.Checked = Not chkCert.Checked

        ' ── Password ──────────────────────────────────────────────────────────
        Dim txtPw As New AppTextBox With {
            .Label = "Your password", .IsPassword = True,
            .Helper = "Confirms this " & If(isPutAway, "stock-in", "receipt") &
                      " is being accepted by you, " &
                      If(String.IsNullOrWhiteSpace(Session.CurrentUsername),
                         "the signed-in user", Session.CurrentUsername) & ".",
            .Location = New Point(0, lblCert.Bottom + Theme.S2), .Width = bw}

        Dim lblErr As New Label With {
            .Text = "",
            .Font = Theme.FontBody,
            .ForeColor = Theme.Danger,
            .AutoSize = False,
            .Location = New Point(0, txtPw.Bottom + 2),
            .Size = New Size(bw, 32),
            .BackColor = Theme.Clear, .UseMnemonic = False
        }

        dlg.Body.Controls.AddRange({summary, txtWho, lblCond, txtRem, lblRemHint,
                                    chkCert, lblCert, txtPw, lblErr})
        lblRemHint.BringToFront()

        Dim btnCancel As AppButton = dlg.AddButton("Cancel", ButtonVariant.Secondary, DialogResult.Cancel)
        Dim btnOk As AppButton = dlg.AddButton(w.ConfirmButton, ButtonVariant.Primary)

        AddHandler btnCancel.Click,
            Sub()
                result = Nothing
                f.Close()
            End Sub

        AddHandler btnOk.Click,
            Sub()
                Dim who As String = txtWho.Text.Trim()
                Dim rem_ As String = txtRem.Text.Trim()

                If who = "" Then
                    lblErr.Text = "Enter the name of the person who " &
                                  If(isPutAway, "stocked in the goods.", "received the goods.")
                    txtWho.Focus()
                    Return
                End If
                If who.Length > 120 Then
                    lblErr.Text = "That name is too long."
                    txtWho.Focus()
                    Return
                End If
                If rbBad.Checked AndAlso rem_ = "" Then
                    lblErr.Text = "Describe the discrepancy in the remarks."
                    txtRem.Focus()
                    Return
                End If
                If rem_.Length > 500 Then
                    lblErr.Text = "Remarks are too long (500 characters maximum)."
                    txtRem.Focus()
                    Return
                End If
                If Not chkCert.Checked Then
                    lblErr.Text = "Tick the certification to confirm you " &
                                  If(isPutAway, "shelved these goods.", "inspected the goods.")
                    Return
                End If
                If txtPw.Text = "" Then
                    lblErr.Text = "Enter your password to confirm."
                    txtPw.Focus()
                    Return
                End If

                ' Fails closed: a database error here is a refusal, not a pass.
                If Not AccountRequests.VerifyCurrentPassword(Session.CurrentUserId, txtPw.Text) Then
                    lblErr.Text = "That password is not correct."
                    txtPw.Focus()
                    txtPw.Field.SelectAll()
                    Return
                End If

                result = New Attestation With {
                    .ReceiverName = who,
                    .ConditionNote = If(rbBad.Checked, "Discrepancy", "Good"),
                    .Remarks = rem_,
                    .Phase = If(isPutAway, PHASE_PUTAWAY, PHASE_RECEIVE)
                }
                f.Close()
            End Sub

        ' Enter confirms, Escape backs out. Escape IS allowed here, unlike the
        ' forced password change: abandoning a receipt is a legitimate choice —
        ' the goods simply stay un-received until someone confirms.
        dlg.Finish(lblErr.Bottom)

        AddHandler f.Shown, Sub() txtWho.Focus()

        Try
            Dim owner As Form = Form.ActiveForm
            If owner Is Nothing OrElse owner Is f Then
                f.StartPosition = FormStartPosition.CenterScreen
                f.ShowDialog()
            Else
                f.ShowDialog(owner)
            End If
        Finally
            f.Dispose()
        End Try

        Return result
    End Function

    ' =========================================================================
    '  PERSISTENCE
    '
    '  Writes the attestation row. Takes the caller's open connection and
    '  transaction so the receipt record commits or rolls back together with
    '  the stock movements it describes — an attestation for goods that were
    '  never booked in, or movements with no attestation, would both be worse
    '  than the previous behaviour.
    ' =========================================================================
    ' Returns the new goods_receipts id, so problem lines can point at it.
    Public Function Save(conn As MySqlConnection, txn As MySqlTransaction,
                         poId As Integer, att As Attestation, totalUnits As Integer) As Integer
        If att Is Nothing Then Return 0

        ' The phase column arrived in migration 12, one release after the table
        ' itself. Writing it unconditionally would break receiving outright on a
        ' database that has section 10 applied but not section 12, so the column
        ' is included only where it exists. Omitting it is safe: the column
        ' defaults to 'receive', which is what every row meant before phases.
        Dim withPhase As Boolean = HasPhaseColumn(conn, txn)

        Using cmd As New MySqlCommand(
            "INSERT INTO goods_receipts " &
            "(po_id, " & If(withPhase, "phase, ", "") &
            "received_by, receiver_name, condition_note, remarks, attested, total_units, received_at) " &
            "VALUES (@po, " & If(withPhase, "@phase, ", "") &
            "@by, @who, @cond, @rem, 1, @units, NOW())", conn, txn)
            cmd.Parameters.AddWithValue("@po", poId)
            If withPhase Then
                cmd.Parameters.AddWithValue("@phase",
                    If(String.IsNullOrWhiteSpace(att.Phase), PHASE_RECEIVE, att.Phase))
            End If
            cmd.Parameters.AddWithValue("@by",
                If(Session.CurrentUserId = 0, CObj(DBNull.Value), CObj(Session.CurrentUserId)))
            cmd.Parameters.AddWithValue("@who", att.ReceiverName)
            cmd.Parameters.AddWithValue("@cond", att.ConditionNote)
            cmd.Parameters.AddWithValue("@rem",
                If(String.IsNullOrWhiteSpace(att.Remarks), CObj(DBNull.Value), CObj(att.Remarks)))
            cmd.Parameters.AddWithValue("@units", totalUnits)
            cmd.ExecuteNonQuery()
            Return CInt(cmd.LastInsertedId)
        End Using
    End Function

    ''' <summary>
    ''' True when goods_receipts carries the phase column (migration 12).
    ''' Runs on the caller's open transaction so it costs no extra connection.
    ''' </summary>
    Private Function HasPhaseColumn(conn As MySqlConnection,
                                    txn As MySqlTransaction) As Boolean
        Try
            Using cmd As New MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.columns " &
                "WHERE table_schema = DATABASE() AND table_name = 'goods_receipts' " &
                "  AND column_name = 'phase'", conn, txn)
                Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("ReceiveConfirmModal.HasPhaseColumn", swallowed)
            ' Unreadable schema means write the pre-phase shape: a saved receipt
            ' without a phase beats a receipt that would not save at all.
            Return False
        End Try
    End Function

    ''' <summary>
    ''' True when the goods_receipts table exists. Probed per commit rather
    ''' than cached, because it is one cheap round-trip against a screen the
    ''' user reaches a handful of times a day, and a cached False would
    ''' outlive the migration being applied mid-session.
    ''' </summary>
    Public Function HasTable() As Boolean
        Try
            Using conn = Db.GetConnection()
                conn.Open()
                Using cmd As New MySqlCommand(
                    "SELECT COUNT(*) FROM information_schema.tables " &
                    "WHERE table_schema = DATABASE() AND table_name = 'goods_receipts'", conn)
                    Return Convert.ToInt32(cmd.ExecuteScalar()) > 0
                End Using
            End Using
        Catch swallowed As Exception
            ErrorLog.Write("ReceiveConfirmModal.HasTable", swallowed)
            ' No access, no table as far as the caller is concerned: it falls
            ' back to receiving without a stored attestation, exactly as before.
            Return False
        End Try
    End Function

End Module
