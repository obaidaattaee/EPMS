// EPMS mockup — fictional demo data. Frameworks contain sample structure only (no real regulatory text).
(function () {
  const TODAY = '2026-12-03';

  const orgUnits = [
    { id: 'EXE', en: 'Executive Office', ar: 'المكتب التنفيذي', head: 'u30', headcount: 42 },
    { id: 'FIN', en: 'Finance', ar: 'المالية', head: 'u02', headcount: 186 },
    { id: 'HR', en: 'Human Resources', ar: 'الموارد البشرية', head: 'u12', headcount: 94 },
    { id: 'IT', en: 'Information Technology', ar: 'تقنية المعلومات', head: 'u14', headcount: 238 },
    { id: 'LEG', en: 'Legal', ar: 'الشؤون القانونية', head: 'u04', headcount: 38 },
    { id: 'CMP', en: 'Compliance', ar: 'الالتزام', head: 'u06', headcount: 27 },
    { id: 'OPS', en: 'Operations', ar: 'العمليات', head: 'u20', headcount: 712 },
    { id: 'PRC', en: 'Procurement', ar: 'المشتريات', head: 'u22', headcount: 64 },
    { id: 'SAL', en: 'Sales', ar: 'المبيعات', head: 'u24', headcount: 418 },
    { id: 'MKT', en: 'Marketing', ar: 'التسويق', head: 'u26', headcount: 86 },
    { id: 'RSK', en: 'Risk Management', ar: 'إدارة المخاطر', head: 'u28', headcount: 31 },
    { id: 'CC', en: 'Customer Care', ar: 'خدمة العملاء', head: 'u32', headcount: 544 }
  ];

  const colors = ['#1E3A8A', '#0EA5E9', '#14B8A6', '#C9A227', '#7C3AED', '#E11D48', '#0D9488', '#2563EB', '#D97706', '#16A34A'];

  // [id, name_en, name_ar, title_en, title_ar, unit, roles, source, status, lastActiveDaysAgo]
  const U = [
    ['u01', 'Sara Al-Qahtani', 'سارة القحطاني', 'Accountant', 'محاسبة', 'FIN', ['employee'], 'SSO', 'active', 0],
    ['u02', 'Khalid Al-Otaibi', 'خالد العتيبي', 'Finance Manager', 'مدير المالية', 'FIN', ['manager', 'employee'], 'SSO', 'active', 0],
    ['u03', 'Noura Al-Harbi', 'نورة الحربي', 'IT Governance Lead', 'قائدة حوكمة التقنية', 'IT', ['author', 'employee'], 'SSO', 'active', 0],
    ['u04', 'Dr. Faisal Al-Shehri', 'د. فيصل الشهري', 'Legal Counsel', 'المستشار القانوني', 'LEG', ['approver', 'employee'], 'SSO', 'active', 0],
    ['u05', 'Reem Al-Dosari', 'ريم الدوسري', 'Policy Program Manager', 'مديرة برنامج السياسات', 'CMP', ['policy_admin', 'employee'], 'SSO', 'active', 0],
    ['u06', 'Omar Al-Zahrani', 'عمر الزهراني', 'Head of Compliance', 'رئيس الالتزام', 'CMP', ['compliance', 'approver', 'employee'], 'SSO', 'active', 0],
    ['u07', 'Lina Haddad', 'لينا حداد', 'Internal Auditor', 'مدققة داخلية', 'RSK', ['auditor'], 'SSO', 'active', 1],
    ['u08', 'Majed Al-Ghamdi', 'ماجد الغامدي', 'Ethics Investigator', 'محقق الأخلاقيات', 'LEG', ['investigator', 'employee'], 'SSO', 'active', 2],
    ['u09', 'Abdullah Al-Mutairi', 'عبدالله المطيري', 'IT Systems Admin', 'مدير أنظمة التقنية', 'IT', ['tenant_admin', 'employee'], 'SSO', 'active', 0],
    ['u10', 'John Carter', 'جون كارتر', 'Vendor · CloudServ Ltd.', 'مورّد · كلاود سيرف', 'PRC', ['external'], 'Local', 'active', 3],
    ['u11', 'Hessa Al-Subaie', 'حصة السبيعي', 'Payroll Specialist', 'أخصائية رواتب', 'FIN', ['employee'], 'SSO', 'active', 1],
    ['u12', 'Turki Al-Anazi', 'تركي العنزي', 'HR Director', 'مدير الموارد البشرية', 'HR', ['author', 'approver', 'employee'], 'SSO', 'active', 0],
    ['u13', 'Mona Al-Shammari', 'منى الشمري', 'Financial Analyst', 'محللة مالية', 'FIN', ['employee'], 'SSO', 'active', 4],
    ['u14', 'Yousef Al-Malki', 'يوسف المالكي', 'CIO', 'الرئيس التنفيذي للتقنية', 'IT', ['approver', 'employee'], 'SSO', 'active', 0],
    ['u15', 'Fahad Al-Rashid', 'فهد الراشد', 'Treasury Officer', 'مسؤول الخزينة', 'FIN', ['employee'], 'SSO', 'active', 9],
    ['u16', 'Amal Al-Juhani', 'أمل الجهني', 'Accounts Payable', 'الحسابات الدائنة', 'FIN', ['employee'], 'SCIM', 'active', 2],
    ['u17', 'Bandar Al-Saud', 'بندر آل سعود', 'Tax Specialist', 'أخصائي ضرائب', 'FIN', ['employee'], 'SSO', 'active', 12],
    ['u18', 'Ruba Al-Khalidi', 'ربى الخالدي', 'Budget Analyst', 'محللة ميزانية', 'FIN', ['employee'], 'SSO', 'active', 1],
    ['u19', 'Saad Al-Qarni', 'سعد القرني', 'Security Engineer', 'مهندس أمن', 'IT', ['author', 'employee'], 'SSO', 'active', 0],
    ['u20', 'Nawaf Al-Bishi', 'نواف البيشي', 'COO', 'الرئيس التنفيذي للعمليات', 'OPS', ['approver', 'employee'], 'SSO', 'active', 1],
    ['u21', 'Dana Al-Omari', 'دانة العمري', 'Data Protection Officer', 'مسؤولة حماية البيانات', 'CMP', ['author', 'employee'], 'SSO', 'active', 0],
    ['u22', 'Hamad Al-Yami', 'حمد اليامي', 'Procurement Head', 'رئيس المشتريات', 'PRC', ['author', 'employee'], 'SSO', 'active', 3],
    ['u23', 'Lama Al-Fahad', 'لمى الفهد', 'Accountant', 'محاسبة', 'FIN', ['employee'], 'SCIM', 'active', 6],
    ['u24', 'Rakan Al-Harthi', 'راكان الحارثي', 'Sales Director', 'مدير المبيعات', 'SAL', ['manager', 'employee'], 'SSO', 'active', 2],
    ['u25', 'Ghada Al-Sulami', 'غادة السلمي', 'Internal Controls', 'الرقابة الداخلية', 'FIN', ['employee'], 'SSO', 'active', 15],
    ['u26', 'Waleed Al-Shahrani', 'وليد الشهراني', 'Marketing Manager', 'مدير التسويق', 'MKT', ['manager', 'employee'], 'SSO', 'active', 5],
    ['u27', 'Afnan Al-Zahrani', 'أفنان الزهراني', 'Accountant', 'محاسبة', 'FIN', ['employee'], 'SSO', 'invited', 30],
    ['u28', 'Sultan Al-Dossary', 'سلطان الدوسري', 'Chief Risk Officer', 'رئيس المخاطر', 'RSK', ['author', 'approver', 'employee'], 'SSO', 'active', 1],
    ['u29', 'Maha Al-Tamimi', 'مها التميمي', 'Collections Officer', 'مسؤولة التحصيل', 'FIN', ['employee'], 'SSO', 'suspended', 41],
    ['u30', 'Eng. Ibrahim Al-Nasser', 'م. إبراهيم الناصر', 'CEO', 'الرئيس التنفيذي', 'EXE', ['approver', 'employee'], 'SSO', 'active', 0],
    ['u31', 'Abeer Al-Hazmi', 'عبير الحازمي', 'HR Business Partner', 'شريكة أعمال الموارد البشرية', 'HR', ['employee'], 'SSO', 'active', 1],
    ['u32', 'Ziyad Al-Mansour', 'زياد المنصور', 'Customer Care Head', 'رئيس خدمة العملاء', 'CC', ['manager', 'employee'], 'SSO', 'active', 2],
    ['u33', 'Nada Al-Ruwaili', 'ندى الرويلي', 'Cost Accountant', 'محاسبة تكاليف', 'FIN', ['employee'], 'SSO', 'active', 3],
    ['u34', 'Mishal Al-Enezi', 'مشعل العنزي', 'Network Engineer', 'مهندس شبكات', 'IT', ['employee'], 'SCIM', 'active', 0],
    ['u35', 'Haya Al-Saleh', 'هيا الصالح', 'Legal Associate', 'مساعدة قانونية', 'LEG', ['employee'], 'SSO', 'active', 7],
    ['u36', 'Osama Al-Khathlan', 'أسامة الخثلان', 'Reporting Analyst', 'محلل تقارير', 'FIN', ['employee'], 'SSO', 'active', 2],
    ['u37', 'Raghad Al-Sharif', 'رغد الشريف', 'Billing Specialist', 'أخصائية فوترة', 'FIN', ['employee'], 'SSO', 'active', 8],
    ['u38', 'Peter Novak', 'بيتر نوفاك', 'Contractor · SecureOps', 'متعاقد · سيكيور أوبس', 'IT', ['external'], 'Local', 'active', 5],
    ['u39', 'Tariq Al-Hamdan', 'طارق الحمدان', 'Fixed Assets', 'الأصول الثابتة', 'FIN', ['employee'], 'SSO', 'active', 19],
    ['u40', 'Jawaher Al-Faisal', 'جواهر الفيصل', 'Accountant', 'محاسبة', 'FIN', ['employee'], 'SSO', 'active', 1]
  ];
  const users = U.map((r, i) => ({
    id: r[0], name_en: r[1], name_ar: r[2], title_en: r[3], title_ar: r[4], unit: r[5], roles: r[6],
    source: r[7], status: r[8], lastActive: r[9], color: colors[i % colors.length],
    initials: r[1].replace(/^(Dr\.|Eng\.)\s/, '').split(' ').map(s => s[0]).slice(0, 2).join(''),
    email: r[1].toLowerCase().replace(/^(dr\.|eng\.)\s/, '').replace(/[^a-z ]/g, '').trim().replace(/\s+/g, '.') + (r[6].includes('external') ? '@partner.example' : '@nour.example')
  }));

  const personas = [
    { role: 'employee', user: 'u01' }, { role: 'manager', user: 'u02' }, { role: 'author', user: 'u03' },
    { role: 'approver', user: 'u04' }, { role: 'policy_admin', user: 'u05' }, { role: 'compliance', user: 'u06' },
    { role: 'auditor', user: 'u07' }, { role: 'investigator', user: 'u08' }, { role: 'tenant_admin', user: 'u09' },
    { role: 'external', user: 'u10' }
  ];

  const docTypes = [
    { code: 'POL', en: 'Policy', ar: 'سياسة', icon: 'shield-check', pattern: 'POL-{DEPT}-{####}', review: 12, workflow: 'wf1', retention: 10, count: 0 },
    { code: 'STD', en: 'Standard', ar: 'معيار', icon: 'ruler', pattern: 'STD-{DEPT}-{####}', review: 24, workflow: 'wf2', retention: 10, count: 0 },
    { code: 'PRC', en: 'Procedure', ar: 'إجراء', icon: 'list-ordered', pattern: 'PRC-{DEPT}-{####}', review: 24, workflow: 'wf2', retention: 7, count: 0 },
    { code: 'GDL', en: 'Guideline', ar: 'دليل إرشادي', icon: 'compass', pattern: 'GDL-{DEPT}-{####}', review: 36, workflow: 'wf3', retention: 5, count: 0 },
    { code: 'FRM', en: 'Form', ar: 'نموذج', icon: 'file-input', pattern: 'FRM-{DEPT}-{####}', review: 36, workflow: 'wf3', retention: 5, count: 0 }
  ];

  const categories = [
    { id: 'sec', en: 'Information Security', ar: 'أمن المعلومات', icon: 'shield', tone: 't-navy' },
    { id: 'hr', en: 'Human Resources', ar: 'الموارد البشرية', icon: 'users', tone: 't-teal' },
    { id: 'fin', en: 'Finance', ar: 'المالية', icon: 'landmark', tone: 't-gold' },
    { id: 'leg', en: 'Legal & Ethics', ar: 'القانون والأخلاقيات', icon: 'scale', tone: 't-violet' },
    { id: 'hs', en: 'Health & Safety', ar: 'الصحة والسلامة', icon: 'hard-hat', tone: 't-amber' },
    { id: 'prc', en: 'Procurement', ar: 'المشتريات', icon: 'shopping-cart', tone: 't-sky' },
    { id: 'priv', en: 'Data Privacy', ar: 'خصوصية البيانات', icon: 'fingerprint', tone: 't-rose' },
    { id: 'ops', en: 'Operations & Risk', ar: 'العمليات والمخاطر', icon: 'activity', tone: 't-green' }
  ];

  // [id, en, ar, cat, owner, unit, ver, status, cls, effective, nextReview, attestRate(null=no attestation), frameworks, translation]
  const D = [
    ['POL-IT-0012', 'Acceptable Use Policy', 'سياسة الاستخدام المقبول', 'sec', 'u03', 'IT', '3.1', 'published', 'internal', '2026-10-01', '2027-10-01', 87, ['f1', 'f3'], 'current'],
    ['POL-HR-0003', 'Code of Conduct', 'مدونة قواعد السلوك', 'hr', 'u12', 'HR', '5.0', 'published', 'internal', '2026-01-15', '2027-01-15', 92, ['f1'], 'current'],
    ['POL-IS-0001', 'Information Security Policy', 'سياسة أمن المعلومات', 'sec', 'u03', 'IT', '4.2', 'published', 'internal', '2026-03-01', '2027-03-01', 81, ['f1', 'f3'], 'current'],
    ['STD-IS-0004', 'Password & Authentication Standard', 'معيار كلمات المرور والمصادقة', 'sec', 'u19', 'IT', '2.3', 'published', 'internal', '2026-06-10', '2028-06-10', 76, ['f1', 'f3'], 'current'],
    ['PRC-IS-0007', 'Incident Response Procedure', 'إجراء الاستجابة للحوادث', 'sec', 'u19', 'IT', '1.4', 'published', 'confidential', '2024-11-15', '2026-11-15', 70, ['f1'], 'outdated'],
    ['POL-PR-0002', 'Personal Data Protection Policy', 'سياسة حماية البيانات الشخصية', 'priv', 'u21', 'CMP', '2.0', 'published', 'internal', '2026-05-20', '2027-05-20', 68, ['f2'], 'current'],
    ['POL-FN-0005', 'Travel & Expense Policy', 'سياسة السفر والمصروفات', 'fin', 'u02', 'FIN', '3.0', 'published', 'internal', '2026-02-01', '2027-02-01', 95, [], 'current'],
    ['POL-LG-0004', 'Anti-Bribery & Corruption Policy', 'سياسة مكافحة الرشوة والفساد', 'leg', 'u04', 'LEG', '2.1', 'published', 'public', '2026-04-12', '2027-04-12', 89, [], 'current'],
    ['POL-HR-0008', 'Remote Work Policy', 'سياسة العمل عن بُعد', 'hr', 'u12', 'HR', '1.2', 'under_revision', 'internal', '2025-09-01', '2026-12-28', 83, [], 'outdated'],
    ['STD-IT-0010', 'Cloud Security Standard', 'معيار أمن الحوسبة السحابية', 'sec', 'u19', 'IT', '2.0', 'in_review', 'internal', '', '', null, ['f1'], 'missing'],
    ['PRC-FN-0011', 'Procurement Approval Procedure', 'إجراء اعتماد المشتريات', 'prc', 'u22', 'PRC', '2.2', 'published', 'internal', '2026-07-01', '2028-07-01', 71, ['f3'], 'current'],
    ['GDL-IS-0003', 'Secure Coding Guideline', 'دليل البرمجة الآمنة', 'sec', 'u19', 'IT', '1.1', 'published', 'internal', '2025-12-01', '2028-12-01', null, ['f1'], 'current'],
    ['POL-HS-0001', 'Health & Safety Policy', 'سياسة الصحة والسلامة', 'hs', 'u20', 'OPS', '3.3', 'published', 'public', '2026-08-01', '2027-08-01', 84, [], 'current'],
    ['POL-LG-0006', 'Conflict of Interest Policy', 'سياسة تعارض المصالح', 'leg', 'u04', 'LEG', '2.0', 'published', 'internal', '2025-11-01', '2026-11-20', 79, [], 'current'],
    ['STD-PR-0002', 'Data Classification Standard', 'معيار تصنيف البيانات', 'priv', 'u21', 'CMP', '1.3', 'published', 'internal', '2026-09-15', '2028-09-15', 73, ['f1', 'f2'], 'current'],
    ['PRC-IT-0014', 'Access Management Procedure', 'إجراء إدارة الصلاحيات', 'sec', 'u03', 'IT', '2.0', 'approved', 'internal', '2026-12-15', '2028-12-15', null, ['f1', 'f3'], 'current'],
    ['POL-FN-0009', 'Delegation of Authority Policy', 'سياسة تفويض الصلاحيات', 'fin', 'u02', 'FIN', '4.0', 'published', 'restricted', '2026-01-01', '2027-01-01', 96, [], 'current'],
    ['PRC-HR-0012', 'Employee Onboarding Procedure', 'إجراء تهيئة الموظفين الجدد', 'hr', 'u12', 'HR', '1.5', 'published', 'internal', '2026-03-10', '2028-03-10', null, [], 'current'],
    ['FRM-FN-0002', 'Expense Claim Form', 'نموذج مطالبة المصروفات', 'fin', 'u02', 'FIN', '1.0', 'published', 'internal', '2026-02-01', '2029-02-01', null, [], 'current'],
    ['POL-IT-0015', 'AI Acceptable Use Policy', 'سياسة الاستخدام المقبول للذكاء الاصطناعي', 'sec', 'u03', 'IT', '0.3', 'draft', 'internal', '', '', null, ['f1'], 'missing'],
    ['STD-IT-0011', 'Backup & Recovery Standard', 'معيار النسخ الاحتياطي والاستعادة', 'sec', 'u19', 'IT', '1.0', 'in_review', 'internal', '', '', null, ['f1', 'f3'], 'missing'],
    ['POL-OP-0003', 'Business Continuity Policy', 'سياسة استمرارية الأعمال', 'ops', 'u28', 'RSK', '2.4', 'published', 'internal', '2025-12-20', '2026-12-20', 77, ['f1'], 'current'],
    ['PRC-PR-0004', 'Data Subject Request Procedure', 'إجراء طلبات أصحاب البيانات', 'priv', 'u21', 'CMP', '1.0', 'published', 'internal', '2026-06-01', '2028-06-01', null, ['f2'], 'current'],
    ['POL-HR-0010', 'Whistleblowing Policy', 'سياسة الإبلاغ عن المخالفات', 'leg', 'u12', 'HR', '2.0', 'published', 'public', '2026-02-20', '2027-02-20', 88, [], 'current'],
    ['GDL-HR-0002', 'Social Media Guideline', 'دليل استخدام وسائل التواصل الاجتماعي', 'hr', 'u12', 'HR', '1.2', 'published', 'public', '2025-06-01', '2028-06-01', null, [], 'current'],
    ['POL-IT-0004', 'Clean Desk Policy', 'سياسة المكتب النظيف', 'sec', 'u03', 'IT', '2.0', 'retired', 'internal', '2022-01-01', '', null, [], 'current'],
    ['STD-IS-0002', 'Encryption Standard', 'معيار التشفير', 'sec', 'u19', 'IT', '1.6', 'published', 'confidential', '2026-04-01', '2028-04-01', 74, ['f1', 'f3'], 'current'],
    ['POL-LG-0001', 'Records Retention Policy', 'سياسة الاحتفاظ بالسجلات', 'leg', 'u04', 'LEG', '1.0', 'archived', 'internal', '2019-01-01', '', null, [], 'current'],
    ['PRC-OP-0008', 'Vendor Risk Assessment Procedure', 'إجراء تقييم مخاطر الموردين', 'ops', 'u28', 'RSK', '0.1', 'draft', 'internal', '', '', null, ['f1'], 'missing'],
    ['POL-RK-0001', 'Enterprise Risk Management Policy', 'سياسة إدارة المخاطر المؤسسية', 'ops', 'u28', 'RSK', '1.1', 'published', 'internal', '2026-01-10', '2027-01-10', 66, ['f1'], 'current']
  ];
  const documents = D.map(r => ({
    id: r[0], title_en: r[1], title_ar: r[2], type: r[0].slice(0, 3), cat: r[3], owner: r[4], unit: r[5], version: r[6],
    status: r[7], cls: r[8], effective: r[9], nextReview: r[10], attestRate: r[11], frameworks: r[12], translation: r[13],
    master: 'en', attest: r[11] !== null, views: 120 + (r[0].charCodeAt(5) * 37) % 2400,
    summary_en: 'Defines the rules and responsibilities for ' + r[1].replace(/ (Policy|Standard|Procedure|Guideline|Form)$/, '').toLowerCase() + ' across Nour Holding Co.',
    summary_ar: 'تحدد القواعد والمسؤوليات الخاصة بـ' + r[2].replace(/^(سياسة|معيار|إجراء|دليل|نموذج)\s/, '') + ' في شركة نور القابضة.'
  }));
  docTypes.forEach(t => { t.count = documents.filter(d => d.type === t.code).length; });

  // Full content for POL-IT-0012 (published v3.1) + proposed v4.0 changes
  const clauses = [
    { key: 'c1', n: '1', h: true, en: 'Purpose', ar: 'الغرض' },
    { key: 'c1-1', n: '1.1', en: 'This policy sets out the acceptable use of Nour Holding Co. information systems, devices, networks and data, to protect the company, its employees and its customers.', ar: 'تحدد هذه السياسة الاستخدام المقبول لأنظمة المعلومات والأجهزة والشبكات والبيانات الخاصة بشركة نور القابضة، لحماية الشركة وموظفيها وعملائها.' },
    { key: 'c2', n: '2', h: true, en: 'Scope', ar: 'النطاق' },
    { key: 'c2-1', n: '2.1', en: 'This policy applies to all employees, contractors, vendors and any other person granted access to company systems, whether on company premises or working remotely.', ar: 'تنطبق هذه السياسة على جميع الموظفين والمتعاقدين والموردين وأي شخص آخر يُمنح صلاحية الوصول إلى أنظمة الشركة، سواء داخل مقار الشركة أو أثناء العمل عن بُعد.' },
    { key: 'c3', n: '3', h: true, en: 'Policy statements', ar: 'بنود السياسة' },
    { key: 'c3-1', n: '3.1', en: 'Company systems are provided for business purposes. Limited personal use is permitted if it does not interfere with work, consume excessive resources or breach any other policy.', ar: 'توفر أنظمة الشركة لأغراض العمل. يُسمح بالاستخدام الشخصي المحدود بشرط ألا يتعارض مع العمل أو يستهلك موارد مفرطة أو يخالف أي سياسة أخرى.' },
    { key: 'c3-2', n: '3.2', en: 'Users must protect their credentials, must not share passwords, and must use multi-factor authentication wherever it is available.', ar: 'يجب على المستخدمين حماية بيانات الدخول الخاصة بهم، وعدم مشاركة كلمات المرور، واستخدام المصادقة متعددة العوامل حيثما كانت متاحة.',
      en_new: 'Users must protect their credentials, must not share passwords, and must use multi-factor authentication on all company systems and remote access.', ar_new: 'يجب على المستخدمين حماية بيانات الدخول الخاصة بهم، وعدم مشاركة كلمات المرور، واستخدام المصادقة متعددة العوامل في جميع أنظمة الشركة والوصول عن بُعد.' },
    { key: 'c3-3', n: '3.3', en: 'Confidential and Restricted information must not be stored on personal devices or personal cloud accounts, or sent to personal email addresses.', ar: 'يُمنع تخزين المعلومات السرية والمقيدة على الأجهزة الشخصية أو حسابات التخزين السحابي الشخصية، أو إرسالها إلى عناوين البريد الإلكتروني الشخصية.' },
    { key: 'c3-4', n: '3.4', en: 'Users must not install unapproved software or browser extensions on company devices.', ar: 'يُمنع تثبيت البرمجيات أو إضافات المتصفح غير المعتمدة على أجهزة الشركة.' },
    { key: 'c3-5', n: '3.5', en: 'Only approved generative AI tools may be used for company work, and Confidential or Restricted information must never be entered into public AI services.', ar: 'لا يجوز استخدام أدوات الذكاء الاصطناعي التوليدي في أعمال الشركة إلا المعتمدة منها، ويُمنع منعاً باتاً إدخال المعلومات السرية أو المقيدة في خدمات الذكاء الاصطناعي العامة.', added: true },
    { key: 'c3-6', n: '3.6', en: 'Lost or stolen devices must be reported to the IT Service Desk within 2 hours.', ar: 'يجب الإبلاغ عن الأجهزة المفقودة أو المسروقة لمكتب خدمة التقنية خلال ساعتين.',
      en_new: 'Lost or stolen devices must be reported to the IT Service Desk within 1 hour.', ar_new: 'يجب الإبلاغ عن الأجهزة المفقودة أو المسروقة لمكتب خدمة التقنية خلال ساعة واحدة.' },
    { key: 'c4', n: '4', h: true, en: 'Monitoring', ar: 'المراقبة' },
    { key: 'c4-1', n: '4.1', en: 'The company may monitor the use of its systems in line with applicable law to ensure security and compliance with this policy.', ar: 'يجوز للشركة مراقبة استخدام أنظمتها وفقاً للأنظمة المعمول بها لضمان الأمن والالتزام بهذه السياسة.' },
    { key: 'c5', n: '5', h: true, en: 'Compliance and exceptions', ar: 'الالتزام والاستثناءات' },
    { key: 'c5-1', n: '5.1', en: 'Violations may lead to disciplinary action. Exceptions must be requested through EPMS and approved before use; they are time-bound and may not exceed 12 months.', ar: 'قد تؤدي المخالفات إلى إجراءات تأديبية. يجب طلب الاستثناءات عبر النظام واعتمادها قبل الاستخدام، وتكون محددة المدة ولا تتجاوز 12 شهراً.' }
  ];

  const versions = [
    { v: '1.0', cls: 'major', date: '2023-04-01', author: 'u03', status: 'archived', en: 'Initial version.', ar: 'الإصدار الأول.' },
    { v: '2.0', cls: 'major', date: '2024-09-15', author: 'u03', status: 'superseded', en: 'Added remote-work and personal device rules.', ar: 'إضافة قواعد العمل عن بعد والأجهزة الشخصية.' },
    { v: '3.0', cls: 'major', date: '2025-10-01', author: 'u19', status: 'superseded', en: 'Aligned with the new data classification standard.', ar: 'المواءمة مع معيار تصنيف البيانات الجديد.' },
    { v: '3.1', cls: 'minor', date: '2026-10-01', author: 'u03', status: 'published', en: 'Clarified limited personal use; editorial fixes.', ar: 'توضيح الاستخدام الشخصي المحدود وتصحيحات تحريرية.' },
    { v: '4.0', cls: 'major', date: '2026-11-28', author: 'u03', status: 'in_review', en: 'New clause on generative AI tools; MFA on all systems; device loss reporting reduced to 1 hour.', ar: 'بند جديد لأدوات الذكاء الاصطناعي التوليدي، والمصادقة متعددة العوامل لكل الأنظمة، وتقليص مهلة الإبلاغ عن فقدان الأجهزة إلى ساعة.' }
  ];

  // My attestation tasks per persona (employee-type)
  const myAttest = [
    { doc: 'POL-IT-0012', due: '2026-12-01', status: 'overdue', campaign: null },
    { doc: 'POL-HR-0003', due: '2026-12-06', status: 'in_progress', campaign: 'cp1' },
    { doc: 'POL-LG-0004', due: '2026-12-10', status: 'assigned', campaign: 'cp1' },
    { doc: 'POL-PR-0002', due: '2026-12-14', status: 'assigned', campaign: null },
    { doc: 'STD-IS-0004', due: '2026-12-17', status: 'assigned', campaign: null }
  ];
  const myHistory = [
    { doc: 'POL-FN-0005', v: '3.0', lang: 'en', at: '2026-02-09T10:14', quiz: 90 },
    { doc: 'POL-IS-0001', v: '4.2', lang: 'ar', at: '2026-03-12T09:02', quiz: 100 },
    { doc: 'POL-HS-0001', v: '3.3', lang: 'en', at: '2026-08-04T13:40', quiz: null },
    { doc: 'POL-HR-0010', v: '2.0', lang: 'ar', at: '2026-03-01T11:25', quiz: 80 },
    { doc: 'POL-FN-0009', v: '4.0', lang: 'en', at: '2026-01-12T08:50', quiz: null },
    { doc: 'POL-RK-0001', v: '1.1', lang: 'en', at: '2026-01-22T15:31', quiz: 85 },
    { doc: 'STD-PR-0002', v: '1.3', lang: 'en', at: '2026-09-20T10:05', quiz: 100 },
    { doc: 'POL-OP-0003', v: '2.4', lang: 'ar', at: '2026-01-05T12:12', quiz: null },
    { doc: 'POL-HR-0003', v: '4.0', lang: 'en', at: '2025-01-20T09:30', quiz: 95 },
    { doc: 'POL-LG-0006', v: '2.0', lang: 'en', at: '2025-11-10T14:00', quiz: 90 },
    { doc: 'PRC-FN-0011', v: '2.2', lang: 'en', at: '2026-07-08T16:45', quiz: null },
    { doc: 'POL-LG-0004', v: '2.0', lang: 'ar', at: '2025-05-02T10:20', quiz: 85 }
  ];

  // Workflow (approval) tasks
  const workflowTasks = [
    { id: 'WT-2291', doc: 'POL-IT-0012', v: '4.0', step_en: 'Legal review', step_ar: 'المراجعة القانونية', stepNo: 2, steps: 4, assignee: 'u04', due: '2026-12-04', cls: 'major', fast: false, submitted: '2026-11-28', author: 'u03' },
    { id: 'WT-2288', doc: 'STD-IT-0010', v: '2.0', step_en: 'Security architecture review', step_ar: 'مراجعة البنية الأمنية', stepNo: 1, steps: 3, assignee: 'u04', due: '2026-12-02', cls: 'major', fast: false, submitted: '2026-11-24', author: 'u19' },
    { id: 'WT-2295', doc: 'STD-IT-0011', v: '1.0', step_en: 'Compliance review', step_ar: 'مراجعة الالتزام', stepNo: 2, steps: 3, assignee: 'u06', due: '2026-12-08', cls: 'major', fast: false, submitted: '2026-11-30', author: 'u19' },
    { id: 'WT-2297', doc: 'POL-HR-0008', v: '2.0', step_en: 'Legal review', step_ar: 'المراجعة القانونية', stepNo: 2, steps: 3, assignee: 'u04', due: '2026-12-09', cls: 'major', fast: true, submitted: '2026-12-01', author: 'u12' },
    { id: 'WT-2280', doc: 'PRC-IS-0007', v: '1.5', step_en: 'Owner manager approval', step_ar: 'اعتماد مدير المالك', stepNo: 1, steps: 2, assignee: 'u14', due: '2026-12-05', cls: 'minor', fast: false, submitted: '2026-11-27', author: 'u19' },
    { id: 'WT-2299', doc: 'POL-LG-0006', v: '2.1', step_en: 'Compliance review', step_ar: 'مراجعة الالتزام', stepNo: 1, steps: 2, assignee: 'u06', due: '2026-12-11', cls: 'minor', fast: false, submitted: '2026-12-02', author: 'u04' }
  ];

  const campaigns = [
    { id: 'cp1', en: 'Annual Code of Conduct 2026', ar: 'الإقرار السنوي بمدونة السلوك 2026', docs: ['POL-HR-0003', 'POL-LG-0004', 'POL-LG-0006', 'POL-HR-0010'], audience: 2480, due: '2026-12-15', start: '2026-11-15', assigned: 2480, opened: 2190, read: 1905, ack: 1587, status: 'active', owner: 'u05' },
    { id: 'cp2', en: 'Security Awareness Q4', ar: 'التوعية الأمنية - الربع الرابع', docs: ['POL-IT-0012', 'POL-IS-0001', 'STD-IS-0004'], audience: 1960, due: '2026-12-31', start: '2026-11-25', assigned: 1960, opened: 1120, read: 820, ack: 588, status: 'active', owner: 'u05' },
    { id: 'cp3', en: 'New Joiner Essentials', ar: 'أساسيات الموظفين الجدد', docs: ['POL-HR-0003', 'POL-IT-0012', 'POL-HS-0001', 'POL-PR-0002'], audience: 64, due: 'rolling', start: '2026-01-01', assigned: 64, opened: 61, read: 58, ack: 55, status: 'active', owner: 'u05' },
    { id: 'cp4', en: 'Data Privacy Refresh', ar: 'تحديث خصوصية البيانات', docs: ['POL-PR-0002', 'STD-PR-0002'], audience: 2480, due: '2026-06-30', start: '2026-05-25', assigned: 2480, opened: 2440, read: 2401, ack: 2368, status: 'completed', owner: 'u05' }
  ];

  const exceptions = [
    { id: 'EXC-0041', doc: 'STD-IS-0004', clause: '3.2', en: 'Legacy SCADA console without MFA', ar: 'وحدة تحكم قديمة بدون مصادقة متعددة', requester: 'u20', unit: 'OPS', l: 4, i: 5, status: 'approved', start: '2026-06-01', expiry: '2026-12-31', controls_en: 'Network isolation; jump host with session recording', controls_ar: 'عزل الشبكة؛ خادم وسيط مع تسجيل الجلسات' },
    { id: 'EXC-0044', doc: 'POL-IT-0012', clause: '3.4', en: 'Design team plugins for Adobe suite', ar: 'إضافات فريق التصميم لحزمة أدوبي', requester: 'u26', unit: 'MKT', l: 2, i: 2, status: 'approved', start: '2026-03-01', expiry: '2027-02-28', controls_en: 'Allow-list of 6 plugins; quarterly review', controls_ar: 'قائمة سماح لست إضافات؛ مراجعة ربع سنوية' },
    { id: 'EXC-0047', doc: 'STD-IS-0002', clause: '4.1', en: 'Payment gateway uses TLS 1.1 until migration', ar: 'بوابة الدفع تستخدم TLS 1.1 حتى الترحيل', requester: 'u14', unit: 'IT', l: 3, i: 5, status: 'pending', start: '2026-12-05', expiry: '2027-03-31', controls_en: 'WAF rules; monitoring; vendor migration plan', controls_ar: 'قواعد جدار حماية التطبيقات؛ مراقبة؛ خطة ترحيل' },
    { id: 'EXC-0039', doc: 'POL-PR-0002', clause: '5.3', en: 'Marketing data transfer to event vendor', ar: 'نقل بيانات التسويق لمورد الفعاليات', requester: 'u26', unit: 'MKT', l: 3, i: 3, status: 'expired', start: '2025-11-01', expiry: '2026-11-01', controls_en: 'DPA signed; pseudonymized list', controls_ar: 'اتفاقية معالجة بيانات؛ قائمة مستعارة' },
    { id: 'EXC-0048', doc: 'POL-FN-0005', clause: '6.2', en: 'Business class for 14h+ flights for sales team', ar: 'درجة الأعمال لرحلات فريق المبيعات الطويلة', requester: 'u24', unit: 'SAL', l: 2, i: 1, status: 'pending', start: '2027-01-01', expiry: '2027-12-31', controls_en: 'Director pre-approval per trip', controls_ar: 'موافقة مسبقة من المدير لكل رحلة' },
    { id: 'EXC-0036', doc: 'PRC-IT-0014', clause: '2.4', en: 'Shared admin account for backup appliance', ar: 'حساب إداري مشترك لجهاز النسخ الاحتياطي', requester: 'u34', unit: 'IT', l: 4, i: 4, status: 'approved', start: '2026-02-01', expiry: '2026-12-20', controls_en: 'Password vault checkout; monthly rotation', controls_ar: 'خزنة كلمات مرور؛ تدوير شهري' },
    { id: 'EXC-0031', doc: 'POL-HR-0008', clause: '3.1', en: 'Remote work from abroad (3 months)', ar: 'العمل عن بعد من الخارج (3 أشهر)', requester: 'u13', unit: 'FIN', l: 2, i: 3, status: 'closed', start: '2026-01-01', expiry: '2026-03-31', controls_en: 'VPN only; no confidential data', controls_ar: 'شبكة خاصة فقط؛ بدون بيانات سرية' },
    { id: 'EXC-0049', doc: 'STD-IS-0004', clause: '3.5', en: 'Service accounts password expiry 365 days', ar: 'انتهاء كلمة مرور حسابات الخدمة 365 يوماً', requester: 'u19', unit: 'IT', l: 3, i: 4, status: 'pending', start: '2026-12-10', expiry: '2027-06-10', controls_en: '32-char random secrets in vault', controls_ar: 'أسرار عشوائية 32 حرفاً في الخزنة' },
    { id: 'EXC-0029', doc: 'POL-IT-0012', clause: '3.3', en: 'Field auditors store files on encrypted USB', ar: 'المدققون الميدانيون يخزنون الملفات على ذاكرة مشفرة', requester: 'u07', unit: 'RSK', l: 3, i: 3, status: 'rejected', start: '2026-05-01', expiry: '2026-10-31', controls_en: 'Hardware-encrypted drives', controls_ar: 'أقراص مشفرة عتادياً' },
    { id: 'EXC-0045', doc: 'PRC-FN-0011', clause: '4.2', en: 'Single-source supplier for ERP support', ar: 'مورد وحيد لدعم نظام تخطيط الموارد', requester: 'u22', unit: 'PRC', l: 2, i: 4, status: 'approved', start: '2026-04-01', expiry: '2027-03-31', controls_en: 'CFO sign-off; annual benchmarking', controls_ar: 'توقيع المدير المالي؛ مقارنة سنوية' }
  ];

  // Frameworks (sample structure only)
  const frameworks = [
    { id: 'f1', en: 'Cybersecurity Controls Framework (sample)', ar: 'إطار ضوابط الأمن السيبراني (نموذج)', short: 'CSCF', version: '2.0', authority_en: 'National regulator (sample)', authority_ar: 'جهة تنظيمية وطنية (نموذج)', active: true, color: '#1E3A8A',
      domains: [{ en: 'Governance', ar: 'الحوكمة', c: 12, m: 11 }, { en: 'Defense', ar: 'التحصين', c: 20, m: 16 }, { en: 'Resilience', ar: 'الصمود', c: 8, m: 5 }, { en: 'Third-party', ar: 'الأطراف الخارجية', c: 6, m: 3 }, { en: 'Cloud', ar: 'الحوسبة السحابية', c: 8, m: 4 }] },
    { id: 'f2', en: 'Personal Data Protection (sample)', ar: 'حماية البيانات الشخصية (نموذج)', short: 'PDP', version: '1.0', authority_en: 'Data authority (sample)', authority_ar: 'جهة البيانات (نموذج)', active: true, color: '#0EA5E9',
      domains: [{ en: 'Principles', ar: 'المبادئ', c: 8, m: 7 }, { en: 'Data subject rights', ar: 'حقوق أصحاب البيانات', c: 6, m: 5 }, { en: 'Security', ar: 'الأمن', c: 5, m: 4 }, { en: 'Transfers', ar: 'النقل', c: 4, m: 1 }, { en: 'Breach handling', ar: 'معالجة الاختراقات', c: 3, m: 3 }] },
    { id: 'f3', en: 'Internal IT Control Set', ar: 'مجموعة ضوابط التقنية الداخلية', short: 'ITC', version: '3.0', authority_en: 'Nour Holding Co.', authority_ar: 'شركة نور القابضة', active: true, color: '#14B8A6',
      domains: [{ en: 'Access', ar: 'الصلاحيات', c: 10, m: 10 }, { en: 'Change', ar: 'التغيير', c: 6, m: 6 }, { en: 'Operations', ar: 'العمليات', c: 8, m: 6 }, { en: 'Backup', ar: 'النسخ الاحتياطي', c: 4, m: 3 }, { en: 'Monitoring', ar: 'المراقبة', c: 6, m: 4 }] },
    { id: 'f4', en: 'Quality Management (sample)', ar: 'إدارة الجودة (نموذج)', short: 'QMS', version: '1.0', authority_en: 'Standards body (sample)', authority_ar: 'جهة معايير (نموذج)', active: false, color: '#C9A227',
      domains: [{ en: 'Context', ar: 'السياق', c: 5, m: 0 }, { en: 'Leadership', ar: 'القيادة', c: 6, m: 1 }, { en: 'Operation', ar: 'التشغيل', c: 9, m: 0 }] }
  ];
  frameworks.forEach(f => { f.controls = f.domains.reduce((a, d) => a + d.c, 0); f.mapped = f.domains.reduce((a, d) => a + d.m, 0); f.pct = Math.round(f.mapped / f.controls * 100); });

  const controls = [
    ['f1', 'CSC-1-1', 0, 'Cybersecurity policy is documented and approved', 'توثيق سياسة الأمن السيبراني واعتمادها', ['POL-IS-0001'], 'full'],
    ['f1', 'CSC-1-2', 0, 'Roles and responsibilities are defined', 'تحديد الأدوار والمسؤوليات', ['POL-IS-0001'], 'full'],
    ['f1', 'CSC-1-3', 0, 'Policies are reviewed periodically', 'مراجعة السياسات دورياً', ['POL-IS-0001', 'POL-IT-0012'], 'full'],
    ['f1', 'CSC-1-4', 0, 'Cybersecurity awareness programme', 'برنامج التوعية بالأمن السيبراني', ['POL-IT-0012'], 'partial'],
    ['f1', 'CSC-2-1', 1, 'Identity and access management', 'إدارة الهويات والصلاحيات', ['PRC-IT-0014', 'STD-IS-0004'], 'full'],
    ['f1', 'CSC-2-2', 1, 'Multi-factor authentication for remote access', 'المصادقة متعددة العوامل للوصول عن بعد', ['STD-IS-0004', 'POL-IT-0012'], 'full'],
    ['f1', 'CSC-2-3', 1, 'Cryptography standards', 'معايير التشفير', ['STD-IS-0002'], 'full'],
    ['f1', 'CSC-2-4', 1, 'Secure software development', 'التطوير الآمن للبرمجيات', ['GDL-IS-0003'], 'partial'],
    ['f1', 'CSC-2-5', 1, 'Email and web protection', 'حماية البريد والويب', [], 'none'],
    ['f1', 'CSC-2-6', 1, 'Data classification and handling', 'تصنيف البيانات والتعامل معها', ['STD-PR-0002', 'POL-IT-0012'], 'full'],
    ['f1', 'CSC-3-1', 2, 'Incident management', 'إدارة الحوادث', ['PRC-IS-0007'], 'full'],
    ['f1', 'CSC-3-2', 2, 'Business continuity', 'استمرارية الأعمال', ['POL-OP-0003'], 'partial'],
    ['f1', 'CSC-3-3', 2, 'Backup and restore testing', 'اختبار النسخ والاستعادة', [], 'none'],
    ['f1', 'CSC-4-1', 3, 'Third-party security requirements', 'متطلبات أمن الأطراف الخارجية', ['PRC-OP-0008'], 'partial'],
    ['f1', 'CSC-4-2', 3, 'Outsourcing risk assessment', 'تقييم مخاطر الإسناد', [], 'none'],
    ['f1', 'CSC-5-1', 4, 'Cloud service security', 'أمن الخدمات السحابية', ['STD-IT-0010'], 'partial'],
    ['f2', 'PDP-1-1', 0, 'Lawful basis for processing', 'الأساس النظامي للمعالجة', ['POL-PR-0002'], 'full'],
    ['f2', 'PDP-2-1', 1, 'Data subject access requests', 'طلبات وصول أصحاب البيانات', ['PRC-PR-0004'], 'full'],
    ['f2', 'PDP-3-1', 2, 'Security of personal data', 'أمن البيانات الشخصية', ['STD-PR-0002', 'STD-IS-0002'], 'full'],
    ['f2', 'PDP-4-1', 3, 'Cross-border transfer safeguards', 'ضمانات النقل خارج الحدود', [], 'none'],
    ['f3', 'ITC-A-01', 0, 'Joiner-mover-leaver access reviews', 'مراجعة صلاحيات الانضمام والتنقل والمغادرة', ['PRC-IT-0014'], 'full'],
    ['f3', 'ITC-C-01', 1, 'Change approval board', 'مجلس اعتماد التغييرات', ['POL-IS-0001'], 'partial'],
    ['f3', 'ITC-O-03', 2, 'Privileged account monitoring', 'مراقبة الحسابات المميزة', ['STD-IS-0004'], 'full'],
    ['f3', 'ITC-B-02', 3, 'Backup retention schedule', 'جدول الاحتفاظ بالنسخ الاحتياطية', ['STD-IT-0011'], 'partial']
  ].map(r => ({ fw: r[0], code: r[1], domain: r[2], title_en: r[3], title_ar: r[4], docs: r[5], coverage: r[6] }));

  const cases = [
    { key: 'VC-7K2P-91', cat_en: 'Conflict of interest', cat_ar: 'تعارض مصالح', doc: 'POL-LG-0006', anon: true, investigator: 'u08', opened: '2026-11-29', status: 'triage', sev: 'high' },
    { key: 'VC-3M8Q-44', cat_en: 'Data misuse', cat_ar: 'إساءة استخدام البيانات', doc: 'POL-PR-0002', anon: false, investigator: 'u08', opened: '2026-11-18', status: 'investigating', sev: 'high' },
    { key: 'VC-9T4L-07', cat_en: 'Harassment', cat_ar: 'تحرش', doc: 'POL-HR-0003', anon: true, investigator: 'u08', opened: '2026-11-02', status: 'investigating', sev: 'critical' },
    { key: 'VC-2B6N-63', cat_en: 'Gifts & hospitality', cat_ar: 'الهدايا والضيافة', doc: 'POL-LG-0004', anon: false, investigator: 'u08', opened: '2026-10-11', status: 'closed_sub', sev: 'medium' },
    { key: 'VC-5H1R-28', cat_en: 'Acceptable use', cat_ar: 'الاستخدام المقبول', doc: 'POL-IT-0012', anon: true, investigator: 'u08', opened: '2026-12-02', status: 'new', sev: 'low' },
    { key: 'VC-8W3D-15', cat_en: 'Expense fraud', cat_ar: 'احتيال في المصروفات', doc: 'POL-FN-0005', anon: false, investigator: 'u08', opened: '2026-09-21', status: 'closed_unsub', sev: 'medium' }
  ];

  const notifications = [
    { icon: 'alarm-clock', tone: 't-red', en: 'Acceptable Use Policy acknowledgment is 2 days overdue', ar: 'إقرار سياسة الاستخدام المقبول متأخر يومين', at: '2h', read: false, href: 'document.html?id=POL-IT-0012' },
    { icon: 'megaphone', tone: 't-navy', en: 'New campaign: Annual Code of Conduct 2026', ar: 'حملة جديدة: الإقرار السنوي بمدونة السلوك 2026', at: '1d', read: false, href: 'tasks.html' },
    { icon: 'stamp', tone: 't-amber', en: 'Approval needed: Acceptable Use Policy v4.0', ar: 'مطلوب اعتماد: سياسة الاستخدام المقبول الإصدار 4.0', at: '5d', read: false, href: 'approval.html?id=WT-2291' },
    { icon: 'message-circle', tone: 't-violet', en: 'Noura replied to your question on clause 3.3', ar: 'ردّت نورة على سؤالك حول البند 3.3', at: '6d', read: true, href: 'document.html?id=POL-IT-0012' },
    { icon: 'file-check-2', tone: 't-green', en: 'Your exception EXC-0044 was approved', ar: 'تم اعتماد طلب الاستثناء EXC-0044', at: '1w', read: true, href: 'requests.html' },
    { icon: 'refresh-cw', tone: 't-sky', en: 'Information Security Policy updated to v4.2', ar: 'تحديث سياسة أمن المعلومات إلى الإصدار 4.2', at: '2w', read: true, href: 'document.html?id=POL-IS-0001' }
  ];

  const activity = [
    { who: 'u11', icon: 'check-circle-2', tone: 't-green', en: 'acknowledged Code of Conduct v5.0', ar: 'أقرّت بمدونة قواعد السلوك 5.0', ago: 2 },
    { who: 'u04', icon: 'stamp', tone: 't-navy', en: 'approved Cloud Security Standard step 1', ar: 'اعتمد الخطوة 1 من معيار أمن الحوسبة السحابية', ago: 8 },
    { who: 'u05', icon: 'send', tone: 't-sky', en: 'published Access Management Procedure v2.0 (scheduled)', ar: 'جدولت نشر إجراء إدارة الصلاحيات 2.0', ago: 21 },
    { who: 'u13', icon: 'file-warning', tone: 't-amber', en: 'requested exception on Encryption Standard', ar: 'طلبت استثناء على معيار التشفير', ago: 34 },
    { who: 'u06', icon: 'map', tone: 't-teal', en: 'mapped 6 clauses to CSCF Defense domain', ar: 'ربط 6 بنود بمجال التحصين في الإطار', ago: 52 },
    { who: 'u03', icon: 'git-branch', tone: 't-violet', en: 'submitted Acceptable Use Policy v4.0', ar: 'أرسلت سياسة الاستخدام المقبول 4.0 للاعتماد', ago: 75 },
    { who: 'u16', icon: 'check-circle-2', tone: 't-green', en: 'acknowledged Security Awareness Q4 (3 docs)', ar: 'أقرّت بحملة التوعية الأمنية (3 وثائق)', ago: 96 },
    { who: 'u07', icon: 'package-check', tone: 't-gold', en: 'exported evidence pack for CSCF Governance', ar: 'صدّرت حزمة أدلة لمجال الحوكمة', ago: 140 }
  ];

  const months_en = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  const months_ar = ['يناير', 'فبراير', 'مارس', 'أبريل', 'مايو', 'يونيو', 'يوليو', 'أغسطس', 'سبتمبر', 'أكتوبر', 'نوفمبر', 'ديسمبر'];
  const trends = {
    attestation: [71, 73, 72, 75, 78, 77, 80, 82, 81, 84, 85, 86],
    published: [3, 4, 2, 5, 3, 6, 2, 4, 3, 5, 4, 2],
    retired: [1, 0, 1, 0, 2, 0, 1, 0, 0, 1, 0, 1],
    approvalDays: [9.2, 8.8, 8.1, 7.9, 7.4, 7.0, 6.8, 6.1, 5.9, 5.6, 5.2, 4.8],
    exceptions: [6, 7, 7, 8, 9, 8, 9, 10, 9, 10, 11, 10],
    aiQuestions: [120, 180, 260, 310, 420, 470, 520, 610, 680, 760, 820, 905],
    aiAnswered: [82, 84, 85, 86, 87, 88, 88, 89, 90, 91, 91, 92],
    coverage: [58, 60, 61, 63, 64, 66, 68, 70, 71, 72, 74, 75],
    violations: [2, 1, 3, 2, 2, 4, 3, 2, 3, 2, 4, 3]
  };

  // Attestation status by department (current open campaigns + assignments)
  const deptAttest = [
    { unit: 'FIN', done: 168, prog: 9, over: 9 }, { unit: 'HR', done: 90, prog: 3, over: 1 }, { unit: 'IT', done: 205, prog: 18, over: 15 },
    { unit: 'LEG', done: 37, prog: 1, over: 0 }, { unit: 'CMP', done: 27, prog: 0, over: 0 }, { unit: 'OPS', done: 520, prog: 96, over: 96 },
    { unit: 'PRC', done: 51, prog: 7, over: 6 }, { unit: 'SAL', done: 302, prog: 61, over: 55 }, { unit: 'MKT', done: 70, prog: 9, over: 7 },
    { unit: 'RSK', done: 30, prog: 1, over: 0 }, { unit: 'CC', done: 398, prog: 80, over: 66 }, { unit: 'EXE', done: 38, prog: 3, over: 1 }
  ];

  // Audit events (hash chained)
  const auditActions = [
    ['document.publish', 'u05', 'PRC-IT-0014 v2.0'], ['attestation.complete', 'u11', 'POL-HR-0003 v5.0'], ['workflow.approve', 'u04', 'STD-IT-0010 v2.0'],
    ['document.read_restricted', 'u02', 'POL-FN-0009 v4.0'], ['config.update', 'u09', 'SSO · Entra ID'], ['export.evidence', 'u07', 'CSCF · Governance'],
    ['exception.request', 'u13', 'EXC-0049'], ['role.assign', 'u09', 'u21 → author'], ['document.submit', 'u03', 'POL-IT-0012 v4.0'],
    ['mapping.create', 'u06', 'POL-IT-0012 §3.5 → CSC-1-4'], ['attestation.decline', 'u17', 'POL-HR-0008 v1.2'], ['user.deprovision', 'u09', 'u29 (SCIM)'],
    ['workflow.return', 'u14', 'PRC-IS-0007 v1.5'], ['document.retire', 'u05', 'POL-IT-0004 v2.0'], ['operator.access_approve', 'u09', 'Ops ticket #4471'],
    ['ai.answer', 'u01', 'Q: personal email?'], ['campaign.create', 'u05', 'Security Awareness Q4'], ['config.update', 'u05', 'Reminder rules'],
    ['attestation.complete', 'u16', 'POL-IT-0012 v3.1'], ['document.read_restricted', 'u30', 'POL-FN-0009 v4.0']
  ];
  const hex = s => { let h = 2166136261; for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619); } return ('00000000' + (h >>> 0).toString(16)).slice(-8); };
  let prev = '0000000a';
  const audit = auditActions.map((a, i) => {
    const d = new Date('2026-12-03T11:40:00'); d.setMinutes(d.getMinutes() - i * 47 - (i * i * 3));
    const h = hex(prev + a[0] + a[2] + i) + hex(a[1] + i);
    const ev = { id: 'AE-' + (90412 - i), at: d.toISOString(), action: a[0], actor: a[1], object: a[2], ip: '10.20.' + (i % 7 + 1) + '.' + (40 + i * 3), prev: prev, hash: h };
    prev = h; return ev;
  });

  const qa = [
    { q_en: 'Can I use my personal email to send work files?', q_ar: 'هل يمكنني استخدام بريدي الشخصي لإرسال ملفات العمل؟', kw: ['personal email', 'email', 'البريد', 'بريدي'], a_en: 'No. Confidential and Restricted information must not be sent to personal email addresses or stored on personal cloud accounts. Use your company email and approved file-sharing tools instead.', a_ar: 'لا. يُمنع إرسال المعلومات السرية والمقيدة إلى عناوين البريد الشخصية أو تخزينها في حسابات التخزين السحابي الشخصية. استخدم بريد الشركة وأدوات المشاركة المعتمدة.', cites: [['POL-IT-0012', '3.1', '3.3'], ['STD-PR-0002', '1.3', '4.2']], conf: 94 },
    { q_en: 'How fast must I report a lost laptop?', q_ar: 'خلال كم يجب أن أبلغ عن فقدان حاسوبي المحمول؟', kw: ['lost', 'laptop', 'stolen', 'فقدان', 'مفقود', 'حاسوب'], a_en: 'Report a lost or stolen device to the IT Service Desk within 2 hours. A proposed update (v4.0, in review) would shorten this to 1 hour.', a_ar: 'يجب الإبلاغ عن الجهاز المفقود أو المسروق لمكتب خدمة التقنية خلال ساعتين. وهناك تحديث مقترح (الإصدار 4.0 قيد المراجعة) سيقلصها إلى ساعة واحدة.', cites: [['POL-IT-0012', '3.1', '3.6']], conf: 91 },
    { q_en: 'What is the daily meal allowance when travelling?', q_ar: 'ما هو بدل الوجبات اليومي أثناء السفر؟', kw: ['travel', 'meal', 'allowance', 'per diem', 'سفر', 'بدل', 'وجبات'], a_en: 'Domestic trips: SAR 250 per day; international trips: SAR 450 per day, paid against the expense claim form within 15 days of return.', a_ar: 'الرحلات الداخلية: 250 ريالاً يومياً؛ الرحلات الدولية: 450 ريالاً يومياً، تُصرف عبر نموذج مطالبة المصروفات خلال 15 يوماً من العودة.', cites: [['POL-FN-0005', '3.0', '6.1'], ['FRM-FN-0002', '1.0', '2']], conf: 88 },
    { q_en: 'Can I use ChatGPT for work?', q_ar: 'هل يمكنني استخدام ChatGPT في العمل؟', kw: ['chatgpt', 'ai', 'gpt', 'ذكاء', 'شات'], a_en: 'Only approved generative AI tools may be used, and you must never enter Confidential or Restricted information into public AI services. This rule is in the proposed v4.0 of the Acceptable Use Policy; the AI Acceptable Use Policy is still a draft.', a_ar: 'يُسمح فقط بأدوات الذكاء الاصطناعي التوليدي المعتمدة، ويُمنع إدخال المعلومات السرية أو المقيدة في الخدمات العامة. هذا البند ضمن الإصدار المقترح 4.0 من سياسة الاستخدام المقبول، وسياسة الذكاء الاصطناعي ما زالت مسودة.', cites: [['POL-IT-0012', '4.0', '3.5']], conf: 72 }
  ];

  const tenants = [
    { id: 't1', name: 'Nour Holding Co.', ar: 'شركة نور القابضة', region: 'KSA', edition: 'shared', plan: 'Enterprise', users: 2480, docs: 342, storage: 48, ai: 1.9, status: 'active', health: 99.98, since: '2026-01-10', sub: 'nour' },
    { id: 't2', name: 'Gulf National Bank', ar: 'بنك الخليج الوطني', region: 'KSA', edition: 'dedicated', plan: 'Enterprise+', users: 14200, docs: 1890, storage: 412, ai: 7.4, status: 'active', health: 99.99, since: '2025-08-01', sub: 'gnb' },
    { id: 't3', name: 'Ministry of Sample Affairs', ar: 'وزارة الشؤون (نموذج)', region: 'KSA', edition: 'onprem', plan: 'Government', users: 23900, docs: 4120, storage: 860, ai: 0, status: 'active', health: 99.95, since: '2025-11-15', sub: 'mosa' },
    { id: 't4', name: 'Desert Logistics', ar: 'لوجستيات الصحراء', region: 'KSA', edition: 'shared', plan: 'Business', users: 860, docs: 118, storage: 12, ai: 0.4, status: 'active', health: 99.97, since: '2026-03-02', sub: 'desertlog' },
    { id: 't5', name: 'Al Waha Hospitals', ar: 'مستشفيات الواحة', region: 'KSA', edition: 'dedicated', plan: 'Enterprise', users: 6100, docs: 2210, storage: 233, ai: 3.1, status: 'active', health: 99.99, since: '2025-10-20', sub: 'alwaha' },
    { id: 't6', name: 'Emirates Retail Group', ar: 'مجموعة الإمارات للتجزئة', region: 'UAE', edition: 'shared', plan: 'Business', users: 3400, docs: 260, storage: 31, ai: 1.2, status: 'active', health: 99.96, since: '2026-05-11', sub: 'erg' },
    { id: 't7', name: 'Nordic Energy AB', ar: 'نورديك للطاقة', region: 'EU', edition: 'shared', plan: 'Enterprise', users: 1900, docs: 412, storage: 27, ai: 0.9, status: 'trial', health: 99.94, since: '2026-11-20', sub: 'nordic' },
    { id: 't8', name: 'Horizon Telecom', ar: 'هورايزن للاتصالات', region: 'KSA', edition: 'shared', plan: 'Business', users: 1150, docs: 96, storage: 9, ai: 0, status: 'suspended', health: 0, since: '2025-12-01', sub: 'horizon' }
  ];

  const services = ['Web app', 'Public API', 'Search', 'AI assistant', 'Notifications', 'File scan'].map((n, i) => ({
    name: n, p95: [182, 240, 610, 2400, 95, 820][i], up: [99.99, 99.98, 99.95, 99.91, 99.99, 99.97][i],
    bars: Array.from({ length: 90 }, (_, k) => ((k * 7 + i * 13) % 53 === 0 ? 'd' : (k * 11 + i * 5) % 29 === 0 ? 'w' : ''))
  }));

  window.MOCK = {
    TODAY, tenant: { en: 'Nour Holding Co.', ar: 'شركة نور القابضة', region: 'KSA · Riyadh', plan: 'Enterprise', users: 2480, sub: 'nour.epms.example' },
    orgUnits, users, personas, docTypes, categories, documents, clauses, versions, myAttest, myHistory, workflowTasks,
    campaigns, exceptions, frameworks, controls, cases, notifications, activity, months_en, months_ar, trends, deptAttest,
    audit, qa, tenants, services
  };
})();
