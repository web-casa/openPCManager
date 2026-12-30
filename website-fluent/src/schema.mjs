// Schema.org JSON-LD @graph builders (strictly aligned with visible page content; zero fabricated ratings).
import { REPO, STORE, VERSION } from './layout.mjs';

const DATE_MODIFIED = '2026-12-29';
const stripMd = (s) => String(s).replace(/`([^`]+)`/g, '$1').replace(/\s+/g, ' ').trim();

function orgNode(siteUrl) {
  return {
    '@type': 'Organization',
    '@id': `${siteUrl}/#organization`,
    name: 'WebCasa',
    url: 'https://web.casa',
    logo: {
      '@type': 'ImageObject',
      url: `${siteUrl}/assets/icon-192.png`,
      width: 192,
      height: 192,
    },
    sameAs: ['https://github.com/web-casa', REPO],
  };
}

function webSiteNode(siteUrl, key) {
  return {
    '@type': 'WebSite',
    '@id': `${siteUrl}/#website`,
    name: key === 'zh' ? '开放电脑管家 OpenPCManager' : 'OpenPCManager',
    alternateName: ['开放电脑管家', 'OpenPCManager'],
    url: `${siteUrl}/`,
    inLanguage: ['zh-CN', 'en'],
    publisher: { '@id': `${siteUrl}/#organization` },
  };
}

function softwareNode(t, siteUrl, path) {
  const isZh = t.key === 'zh';
  return {
    '@type': 'SoftwareApplication',
    '@id': `${siteUrl}/#app`,
    name: isZh ? '开放电脑管家 OpenPCManager' : 'OpenPCManager',
    alternateName: ['开放电脑管家', 'OpenPCManager', 'openPCManager'],
    url: `${siteUrl}${path}`,
    description: t.description,
    applicationCategory: 'UtilitiesApplication',
    applicationSubCategory: isZh ? '系统维护与清理工具' : 'System Utilities',
    operatingSystem: 'Windows 10 2004+, Windows 11 (x64, ARM64)',
    softwareVersion: VERSION,
    dateModified: DATE_MODIFIED,
    license: 'https://www.gnu.org/licenses/gpl-3.0.html',
    isAccessibleForFree: true,
    inLanguage: ['zh-CN', 'en', 'zh-Hant', 'de'],
    offers: {
      '@type': 'Offer',
      price: '0',
      priceCurrency: 'USD',
    },
    downloadUrl: `${REPO}/releases/tag/v${VERSION}`,
    installUrl: STORE,
    releaseNotes: `${siteUrl}${isZh ? '/changelog/' : '/en/changelog/'}`,
    sameAs: [REPO],
    image: `${siteUrl}/assets/og-${t.key}.png`,
    screenshot: [
      `${siteUrl}/assets/features/security-hub.png`,
      `${siteUrl}/assets/features/cleanup-explain.png`,
      `${siteUrl}/assets/features/space-treemap.png`,
      `${siteUrl}/assets/features/recovery-center.png`,
    ],
    featureList: isZh
      ? [
          '102 条公开清理规则，先列清单、一次性批准后执行',
          '基于 Microsoft Defender 的六宫格安全中心（ASR / CFA / 持久化审计）',
          '只读 Treemap 空间地图、硬链接去重与 30 份磁盘快照变化追踪',
          '三级去重流水线（XxHash3 + SHA-256），每组强制保留至少 1 份',
          '统一恢复中心（隔离区、PATH 50 份备份轮换、代理 5 字段冲突检测）',
          '免驱动硬件健康监控（零第三方内核驱动，不含 WinRing0）',
          '默认离线零后台发包的网络诊断与 7 大故障诊断向导',
          'pcctl 命令行与 16 个只读脱敏本地 stdio MCP 工具',
          '简约 / 经典双外壳、9 套主题风格与 56px 四模式桌面悬浮球',
        ]
      : [
          '102 public cleanup rules with separated scan, plan, one-time approval, and handle verification',
          '6-card Microsoft Defender Security Center with ASR, Controlled Folder Access, and persistence audits',
          'Read-only Treemap space map with hard-link deduplication and 30-snapshot disk change tracking',
          '3-stage duplicate finder (XxHash3 + SHA-256) with mandatory keep-one-copy guard',
          'Unified Recovery Center with 50-version PATH backup rotation and 5-field proxy conflict detection',
          'Driverless hardware health monitoring (zero third-party kernel drivers, no WinRing0)',
          'Offline-first network diagnostics and 7-scenario troubleshooting wizard',
          'pcctl CLI and 16 read-only, redacted local stdio MCP tools',
          'Simple / Classic shells, 9 built-in themes, and opt-in 56px four-mode floating orb',
        ],
    author: { '@id': `${siteUrl}/#organization` },
    publisher: { '@id': `${siteUrl}/#organization` },
  };
}

function breadcrumbNode(siteUrl, path, items) {
  return {
    '@type': 'BreadcrumbList',
    '@id': `${siteUrl}${path}#breadcrumb`,
    itemListElement: items.map(([name, item], i) => ({
      '@type': 'ListItem',
      position: i + 1,
      name,
      item,
    })),
  };
}

function faqNode(siteUrl, path, items) {
  return {
    '@type': 'FAQPage',
    '@id': `${siteUrl}${path}#faq`,
    mainEntity: items.map(([q, a]) => ({
      '@type': 'Question',
      name: stripMd(q),
      acceptedAnswer: {
        '@type': 'Answer',
        text: stripMd(a),
      },
    })),
  };
}

export function homeSchema({ t, siteUrl, path }) {
  if (!siteUrl) return null;
  return {
    '@context': 'https://schema.org',
    '@graph': [
      orgNode(siteUrl),
      webSiteNode(siteUrl, t.key),
      softwareNode(t, siteUrl, path),
      faqNode(siteUrl, path, t.faq.items),
    ],
  };
}

export function featuresHubSchema({ t, siteUrl, path, features }) {
  if (!siteUrl) return null;
  const isZh = t.key === 'zh';
  const homeUrl = isZh ? `${siteUrl}/` : `${siteUrl}/en/`;
  const hubUrl = `${siteUrl}${path}`;
  return {
    '@context': 'https://schema.org',
    '@graph': [
      orgNode(siteUrl),
      webSiteNode(siteUrl, t.key),
      {
        '@type': 'CollectionPage',
        '@id': `${hubUrl}#page`,
        url: hubUrl,
        name: t.feat.hubPageTitle,
        description: t.feat.hubDescription,
        inLanguage: t.lang,
        dateModified: DATE_MODIFIED,
        isPartOf: { '@id': `${siteUrl}/#website` },
        mainEntity: { '@id': `${hubUrl}#list` },
      },
      {
        '@type': 'ItemList',
        '@id': `${hubUrl}#list`,
        numberOfItems: features.length,
        itemListElement: features.map((f, i) => ({
          '@type': 'ListItem',
          position: i + 1,
          name: f[t.key].name,
          url: `${siteUrl}${isZh ? '' : '/en'}/features/${f.slug}/`,
        })),
      },
      breadcrumbNode(siteUrl, path, [
        [t.docs.home, homeUrl],
        [t.feat.hubTitle, hubUrl],
      ]),
    ],
  };
}

export function featureSchema({ t, siteUrl, path, feature, slug }) {
  if (!siteUrl) return null;
  const isZh = t.key === 'zh';
  const c = feature[t.key];
  const homeUrl = isZh ? `${siteUrl}/` : `${siteUrl}/en/`;
  const hubUrl = isZh ? `${siteUrl}/features/` : `${siteUrl}/en/features/`;
  const pageUrl = `${siteUrl}${path}`;
  return {
    '@context': 'https://schema.org',
    '@graph': [
      orgNode(siteUrl),
      webSiteNode(siteUrl, t.key),
      {
        '@type': 'WebPage',
        '@id': `${pageUrl}#page`,
        url: pageUrl,
        name: c.pageTitle,
        description: c.description,
        inLanguage: t.lang,
        dateModified: DATE_MODIFIED,
        isPartOf: { '@id': `${siteUrl}/#website` },
        about: { '@id': `${siteUrl}/#app` },
        breadcrumb: { '@id': `${pageUrl}#breadcrumb` },
      },
      softwareNode(t, siteUrl, isZh ? '/' : '/en/'),
      breadcrumbNode(siteUrl, path, [
        [t.docs.home, homeUrl],
        [t.feat.hubTitle, hubUrl],
        [c.name, pageUrl],
      ]),
      ...(c.faq?.length ? [faqNode(siteUrl, path, c.faq)] : []),
    ],
  };
}

export function docSchema({ t, siteUrl, path, doc }) {
  if (!siteUrl) return null;
  const isZh = t.key === 'zh';
  const homeUrl = isZh ? `${siteUrl}/` : `${siteUrl}/en/`;
  const pageUrl = `${siteUrl}${path}`;
  return {
    '@context': 'https://schema.org',
    '@graph': [
      orgNode(siteUrl),
      webSiteNode(siteUrl, t.key),
      {
        '@type': 'WebPage',
        '@id': `${pageUrl}#page`,
        url: pageUrl,
        name: doc.pageTitle,
        description: doc.description,
        inLanguage: t.lang,
        dateModified: DATE_MODIFIED,
        isPartOf: { '@id': `${siteUrl}/#website` },
        breadcrumb: { '@id': `${pageUrl}#breadcrumb` },
      },
      breadcrumbNode(siteUrl, path, [
        [t.docs.home, homeUrl],
        [doc.title, pageUrl],
      ]),
    ],
  };
}
