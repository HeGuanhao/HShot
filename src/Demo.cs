using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HShot
{
    // Small, deterministic vector pages for trying page selection and rerendering offline.
    internal static class Demo
    {
        private static string Text(int x, int y, int pt, string value)
        {
            return String.Format(CultureInfo.InvariantCulture, "BT /F {0} Tf {1} {2} Td ({3}) Tj ET\n", pt, x, y, value);
        }

        private static string Page(bool details)
        {
            var s = new StringBuilder();
            s.Append("0.065 0.20 0.26 rg 0 328 640 52 re f\n1 1 1 rg\n");
            s.Append(Text(30, 348, 16, "HShot    /    Service report"));
            s.Append(Text(509, 348, 10, details ? "DETAILS    02 / 02" : "OVERVIEW    01 / 02"));
            s.Append("0.09 0.18 0.26 rg\n");
            s.Append(Text(32, 291, 19, details ? "Endpoint details" : "Response time"));
            s.Append("0.34 0.41 0.5 rg\n");
            s.Append(Text(32, 270, 10, "SAMPLE DATA     /     Last 24 hours     /     Local PDF"));
            if (details)
            {
                s.Append(Text(34, 232, 11, "Endpoint") + Text(265, 232, 11, "Requests") + Text(450, 232, 11, "Latency"));
                var labels = new[] { "Orders", "Payments", "Catalog", "Reports", "Archive" };
                for (int i = 0; i < labels.Length; i++)
                {
                    int y = 200 - i * 33;
                    s.AppendFormat(CultureInfo.InvariantCulture, "0.82 0.87 0.91 RG 0.5 w 32 {0} m 608 {0} l S\n", y + 20);
                    s.Append("0.1 0.2 0.32 rg\n" + Text(34, y, 12, labels[i]) + Text(265, y, 12, (18250 - i * 3142).ToString(CultureInfo.InvariantCulture)));
                    s.Append("0 0.45 0.38 rg\n" + Text(450, y, 12, (43 + i * 13).ToString(CultureInfo.InvariantCulture) + " ms"));
                }
            }
            else
            {
                s.Append("0.04 0.43 0.36 rg\n" + Text(32, 220, 28, "52 ms"));
                s.Append("0.12 0.24 0.34 rg\n" + Text(245, 220, 28, "99.98%") + Text(458, 220, 28, "186,420"));
                s.Append("0.34 0.41 0.5 rg\n" + Text(32, 202, 10, "Median latency") + Text(245, 202, 10, "Success rate") + Text(458, 202, 10, "Total requests"));
                s.Append("0.82 0.87 0.91 RG 0.5 w 32 175 m 608 175 l 32 142 m 608 142 l 32 109 m 608 109 l 32 76 m 608 76 l S\n");
                s.Append("0.00 0.48 0.39 RG 1.7 w 1 j 32 95 m 69 114 l 103 105 l 140 141 l 177 124 l 210 158 l 247 103 l 284 129 l 319 119 l 355 128 l 392 143 l 428 108 l 465 128 l 501 94 l 537 115 l 572 100 l 608 124 l S\n");
                s.Append(Text(32, 56, 9, "00:00") + Text(310, 56, 9, "12:00") + Text(584, 56, 9, "24:00"));
            }
            s.Append("0.37 0.43 0.49 rg\n" + Text(32, 22, 9, "HShot     /     Try cropping this page, adding an arrow and exporting at a different width."));
            return s.ToString();
        }

        public static byte[] Pdf()
        {
            string first = Page(false), second = Page(true);
            const string leaf = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 640 380] /Resources << /Font << /F 3 0 R >> >> /Contents ";
            var objects = new[]
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [4 0 R 6 0 R] /Count 2 >>",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                leaf + "5 0 R >>", "<< /Length " + first.Length + " >>\nstream\n" + first + "endstream",
                leaf + "7 0 R >>", "<< /Length " + second.Length + " >>\nstream\n" + second + "endstream"
            };
            var file = new StringBuilder("%PDF-1.4\n");
            var offsets = new List<int>();
            foreach (string obj in objects)
            {
                offsets.Add(file.Length);
                file.Append(offsets.Count + " 0 obj\n" + obj + "\nendobj\n");
            }
            int start = file.Length;
            file.Append("xref\n0 8\n0000000000 65535 f \n");
            foreach (int offset in offsets) file.Append(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            file.Append("trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n" + start + "\n%%EOF\n");
            return Encoding.ASCII.GetBytes(file.ToString());
        }
    }
}
