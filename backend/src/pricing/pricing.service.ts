import {
  BadRequestException,
  ConflictException,
  Injectable,
  NotFoundException,
} from '@nestjs/common';
import { Prisma } from '@prisma/client';
import { Response } from 'express';
import { promises as fs } from 'fs';
import * as path from 'path';
import { PrismaService } from '../prisma/prisma.service';
import { AssignPcGroupDto } from './dto/assign-pc-group.dto';
import { CreateGroupRateDto } from './dto/create-group-rate.dto';
import { SetClientRuntimeSettingsDto } from './dto/set-client-runtime-settings.dto';
import { SetDefaultRateDto } from './dto/set-default-rate.dto';
import { UpdateGroupRateDto } from './dto/update-group-rate.dto';

const DEFAULT_GROUP_NAME = 'Mặc định';
const DEFAULT_HOURLY_RATE = 5000;
const DEFAULT_MEMBER_HOURLY_RATE = 5000;
const CLIENT_READY_AUTO_SHUTDOWN_KEY = '__CLIENT_READY_AUTO_SHUTDOWN_MINUTES__';
const DEFAULT_READY_AUTO_SHUTDOWN_MINUTES = 3;
const CLIENT_LOCK_SCREEN_BACKGROUND_MODE_KEY = '__CLIENT_LOCK_SCREEN_BACKGROUND_MODE__';
const CLIENT_LOCK_SCREEN_BACKGROUND_URL_KEY = '__CLIENT_LOCK_SCREEN_BACKGROUND_URL__';
const CLIENT_MEMBER_WITHDRAW_ENABLED_KEY = '__CLIENT_MEMBER_WITHDRAW_ENABLED__';
const CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY = '__CLIENT_MEMBER_TOPUP_REQUEST_ENABLED__';
const CLIENT_AUTO_APPROVE_MEMBER_TOPUP_KEY = '__CLIENT_AUTO_APPROVE_MEMBER_TOPUP__';
const CLIENT_ALLOW_SELF_REGISTER_KEY = '__CLIENT_ALLOW_SELF_REGISTER__';
const CLIENT_ALLOW_SYSTEM_TAB_KEY = '__CLIENT_ALLOW_SYSTEM_TAB__';
const CLIENT_LOCK_SCREEN_INTERVAL_SECONDS_KEY = '__CLIENT_LOCK_SCREEN_INTERVAL_SECONDS__';
const DEFAULT_LOCK_SCREEN_INTERVAL_SECONDS = 5;
const DEFAULT_LOCK_SCREEN_BACKGROUND_MODE = 'none';
const DEFAULT_MEMBER_WITHDRAW_ENABLED = true;
const DEFAULT_MEMBER_TOPUP_REQUEST_ENABLED = true;
const DEFAULT_AUTO_APPROVE_MEMBER_TOPUP = false;
const DEFAULT_ALLOW_CLIENT_SELF_REGISTER = true;
const DEFAULT_ALLOW_CLIENT_SYSTEM_TAB = true;
const CLIENT_AUTO_COLLAPSE_INTERVAL_SECONDS_KEY = '__CLIENT_AUTO_COLLAPSE_INTERVAL_SECONDS__';
const DEFAULT_AUTO_COLLAPSE_INTERVAL_SECONDS = 0;
const CLIENT_GAME_LAUNCHER_PATH_KEY = '__CLIENT_GAME_LAUNCHER_PATH__';
const CLIENT_VPN_ENABLED_KEY = '__CLIENT_VPN_ENABLED__';
const CLIENT_VPN_LOCAL_INSTALLER_PATH_KEY = '__CLIENT_VPN_LOCAL_INSTALLER_PATH__';
const CLIENT_VPN_DOWNLOAD_URL_KEY = '__CLIENT_VPN_DOWNLOAD_URL__';
const DEFAULT_VPN_ENABLED = true;
const DEFAULT_VPN_LOCAL_INSTALLER_PATH = 'D:\\Games\\Tools\\Cloudflare_WARP_Release-x64.msi';
const DEFAULT_VPN_DOWNLOAD_URL = 'https://1111-releases.cloudflareclient.com/windows/Cloudflare_WARP_Release-x64.msi';
const VIETQR_BANK_ID_KEY = '__VIETQR_BANK_ID__';
const VIETQR_ACCOUNT_NO_KEY = '__VIETQR_ACCOUNT_NO__';
const VIETQR_ACCOUNT_NAME_KEY = '__VIETQR_ACCOUNT_NAME__';
const CLIENT_MAX_MEMBER_TOPUP_AMOUNT_KEY = '__CLIENT_MAX_MEMBER_TOPUP_AMOUNT__';
const DEFAULT_MAX_MEMBER_TOPUP_AMOUNT = 100000;
const CLIENT_DESKTOP_WALLPAPER_ENABLED_KEY = '__CLIENT_DESKTOP_WALLPAPER_ENABLED__';
const CLIENT_DESKTOP_WALLPAPER_URL_KEY = '__CLIENT_DESKTOP_WALLPAPER_URL__';
const CLIENT_DESKTOP_WALLPAPER_STYLE_KEY = '__CLIENT_DESKTOP_WALLPAPER_STYLE__';
const DEFAULT_DESKTOP_WALLPAPER_STYLE = 'fill';
const CLIENT_RAM_CLEANER_ENABLED_KEY = 'client_ram_cleaner_enabled';
const DEFAULT_RAM_CLEANER_ENABLED = true;
const CLIENT_AUTO_CLEAN_RAM_ON_LOCK_KEY = 'client_auto_clean_ram_on_lock';
const DEFAULT_AUTO_CLEAN_RAM_ON_LOCK = true;
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_ENABLED_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_ENABLED__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR__';
const CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE_KEY = '__CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE__';
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE = 'CyberS - PHẦN MỀM QUẢN LÝ PHÒNG MÁY';
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE = 'ĐƠN GIẢN - TỐI ƯU - HIỆU QUẢ';
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT = 'Hệ thống quản lý máy trạm tối ưu cho Cyber Game\nMột sản phẩm của CyberS Group/Team';
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE = 22;
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE = 14;
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR = 'gold';
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR = '#38BDF8';
const DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE = 'neon';
const CLIENT_LOCK_SCREEN_TOP_LEFT_ENABLED_KEY = '__CLIENT_LOCK_SCREEN_TOP_LEFT_ENABLED__';
const CLIENT_LOCK_SCREEN_TOP_LEFT_TEXT_KEY = '__CLIENT_LOCK_SCREEN_TOP_LEFT_TEXT__';
const CLIENT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE_KEY = '__CLIENT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE__';
const CLIENT_LOCK_SCREEN_TOP_LEFT_COLOR_KEY = '__CLIENT_LOCK_SCREEN_TOP_LEFT_COLOR__';
const DEFAULT_LOCK_SCREEN_TOP_LEFT_ENABLED = false;
const DEFAULT_LOCK_SCREEN_TOP_LEFT_TEXT = 'Cyber Game Club';
const DEFAULT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE = 18;
const DEFAULT_LOCK_SCREEN_TOP_LEFT_COLOR = '#FFFFFF';
const CLIENT_LOCK_SCREEN_BOTTOM_LEFT_ENABLED_KEY = '__CLIENT_LOCK_SCREEN_BOTTOM_LEFT_ENABLED__';
const CLIENT_LOCK_SCREEN_BOTTOM_LEFT_TEXT_KEY = '__CLIENT_LOCK_SCREEN_BOTTOM_LEFT_TEXT__';
const CLIENT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE_KEY = '__CLIENT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE__';
const CLIENT_LOCK_SCREEN_BOTTOM_LEFT_COLOR_KEY = '__CLIENT_LOCK_SCREEN_BOTTOM_LEFT_COLOR__';
const DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_ENABLED = false;
const DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_TEXT = '';
const DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE = 18;
const DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_COLOR = '#FFFFFF';
const LOCK_SCREEN_MEDIA_DIR = path.join(
  process.cwd(),
  'storage',
  'lock-screen-media',
);
const MAX_LOCK_SCREEN_MEDIA_SIZE_BYTES = 100 * 1024 * 1024;
const DESKTOP_WALLPAPER_DIR = path.join(
  process.cwd(),
  'storage',
  'desktop-wallpapers',
);
const MAX_WALLPAPER_SIZE_BYTES = 25 * 1024 * 1024; // 25MB

import { RealtimeService } from '../realtime/realtime.service';

@Injectable()
export class PricingService {
  constructor(
    private readonly prisma: PrismaService,
    private readonly realtime: RealtimeService,
  ) {}

  async getPricingSettings() {
    const defaultGroup = await this.ensureDefaultGroup();
    const groups = await this.prisma.pcGroup.findMany({
      include: {
        _count: {
          select: { pcs: true },
        },
      },
      orderBy: [{ isDefault: 'desc' }, { name: 'asc' }],
    });

    return {
      defaultRatePerHour: Number(defaultGroup.hourlyRate),
      defaultMemberRatePerHour: Number(defaultGroup.memberHourlyRate),
      defaultGroupId: defaultGroup.id,
      groups: groups.map((group) => ({
        id: group.id,
        name: group.name,
        hourlyRate: Number(group.hourlyRate),
        memberHourlyRate: Number(group.memberHourlyRate),
        isDefault: group.isDefault,
        machineCount: group._count.pcs,
      })),
      serverTime: new Date().toISOString(),
    };
  }

  async getClientRuntimeSettings() {
    const [
      config,
      modeSetting,
      urlSetting,
      pricingStepSetting,
      minimumChargeSetting,
      memberWithdrawSetting,
      memberTopupRequestSetting,
      autoApproveMemberTopupSetting,
      allowClientSelfRegisterSetting,
      allowClientSystemTabSetting,
      intervalSetting,
      collapseSetting,
      gameLauncherPathSetting,
      vietQrBankIdSetting,
      vietQrAccountNoSetting,
      vietQrAccountNameSetting,
      maxMemberTopupAmountSetting,
      topupPromoEnabledSetting,
      topupPromoTiersSetting,
      vpnEnabledSetting,
      vpnLocalInstallerPathSetting,
      vpnDownloadUrlSetting,
      desktopWallpaperEnabledSetting,
      desktopWallpaperUrlSetting,
      desktopWallpaperStyleSetting,
      ramCleanerEnabledSetting,
      autoCleanRamOnLockSetting,
      announcementEnabledSetting,
      announcementTitleSetting,
      announcementSubtitleSetting,
      announcementContentSetting,
      announcementTitleSizeSetting,
      announcementContentSizeSetting,
      announcementTitleColorSetting,
      announcementSubtitleColorSetting,
      announcementShadowModeSetting,
      topLeftEnabledSetting,
      topLeftTextSetting,
      topLeftFontSizeSetting,
      topLeftColorSetting,
      bottomLeftEnabledSetting,
      bottomLeftTextSetting,
      bottomLeftFontSizeSetting,
      bottomLeftColorSetting,
    ] = await Promise.all([
      this.ensureClientRuntimeSettings(),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_BACKGROUND_MODE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_BACKGROUND_URL_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: 'PRICING_STEP' },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: 'MINIMUM_CHARGE' },
      }),
      this.ensureMemberWithdrawSetting(),
      this.ensureMemberTopupRequestSetting(),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_AUTO_APPROVE_MEMBER_TOPUP_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_ALLOW_SELF_REGISTER_KEY },
      }),
      this.ensureAllowClientSystemTabSetting(),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_INTERVAL_SECONDS_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_AUTO_COLLAPSE_INTERVAL_SECONDS_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_GAME_LAUNCHER_PATH_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: VIETQR_BANK_ID_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: VIETQR_ACCOUNT_NO_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: VIETQR_ACCOUNT_NAME_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_MAX_MEMBER_TOPUP_AMOUNT_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: 'TOPUP_PROMO_ENABLED' },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: 'TOPUP_PROMO_TIERS' },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_VPN_ENABLED_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_VPN_LOCAL_INSTALLER_PATH_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_VPN_DOWNLOAD_URL_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_DESKTOP_WALLPAPER_ENABLED_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_DESKTOP_WALLPAPER_URL_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_DESKTOP_WALLPAPER_STYLE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_RAM_CLEANER_ENABLED_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_AUTO_CLEAN_RAM_ON_LOCK_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_ENABLED_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_ENABLED_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_TEXT_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_COLOR_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_ENABLED_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_TEXT_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE_KEY },
      }),
      this.prisma.appSetting.findUnique({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_COLOR_KEY },
      }),
    ]);

    const rawReadyMinutes = Number(config.pricePerMinute);
    const readyAutoShutdownMinutes = Number.isFinite(rawReadyMinutes)
      ? Math.min(20, Math.max(0, Math.round(rawReadyMinutes)))
      : DEFAULT_READY_AUTO_SHUTDOWN_MINUTES;

    return {
      readyAutoShutdownMinutes,
      lockScreenBackgroundMode: this.normalizeLockScreenBackgroundMode(
        modeSetting?.value,
      ),
      lockScreenBackgroundUrl: (urlSetting?.value ?? '').trim(),
      lockScreenIntervalSeconds: intervalSetting
        ? Math.max(1, Number(intervalSetting.value) || DEFAULT_LOCK_SCREEN_INTERVAL_SECONDS)
        : DEFAULT_LOCK_SCREEN_INTERVAL_SECONDS,
      pricingStep: pricingStepSetting ? Number(pricingStepSetting.value) : 1000,
      minimumCharge: minimumChargeSetting ? Number(minimumChargeSetting.value) : 1000,
      allowMemberWithdraw: this.parseBooleanSetting(
        memberWithdrawSetting?.value,
        DEFAULT_MEMBER_WITHDRAW_ENABLED,
      ),
      allowMemberTopupRequest: this.parseBooleanSetting(
        memberTopupRequestSetting?.value,
        DEFAULT_MEMBER_TOPUP_REQUEST_ENABLED,
      ),
      autoApproveMemberTopup: this.parseBooleanSetting(
        autoApproveMemberTopupSetting?.value,
        DEFAULT_AUTO_APPROVE_MEMBER_TOPUP,
      ),
      allowClientSelfRegister: this.parseBooleanSetting(
        allowClientSelfRegisterSetting?.value,
        DEFAULT_ALLOW_CLIENT_SELF_REGISTER,
      ),
      allowClientSystemTab: this.parseBooleanSetting(
        allowClientSystemTabSetting?.value,
        DEFAULT_ALLOW_CLIENT_SYSTEM_TAB,
      ),
      autoCollapseIntervalSeconds: collapseSetting
        ? Math.max(0, isNaN(Number(collapseSetting.value)) ? DEFAULT_AUTO_COLLAPSE_INTERVAL_SECONDS : Number(collapseSetting.value))
        : DEFAULT_AUTO_COLLAPSE_INTERVAL_SECONDS,
      gameLauncherPath: (gameLauncherPathSetting?.value ?? '').trim(),
      vietQrBankId: (vietQrBankIdSetting?.value ?? 'VCB').trim(),
      vietQrAccountNo: (vietQrAccountNoSetting?.value ?? '0071001072225').trim(),
      vietQrAccountName: vietQrAccountNameSetting?.value || null,
      maxMemberTopupAmount: maxMemberTopupAmountSetting
        ? (Number(maxMemberTopupAmountSetting.value) || DEFAULT_MAX_MEMBER_TOPUP_AMOUNT)
        : DEFAULT_MAX_MEMBER_TOPUP_AMOUNT,
      topupPromoEnabled: topupPromoEnabledSetting?.value === 'true',
      topupPromoTiers: topupPromoTiersSetting?.value || '[]',
      vpnEnabled: this.parseBooleanSetting(
        vpnEnabledSetting?.value,
        DEFAULT_VPN_ENABLED,
      ),
      vpnLocalInstallerPath: (vpnLocalInstallerPathSetting?.value ?? DEFAULT_VPN_LOCAL_INSTALLER_PATH).trim(),
      vpnDownloadUrl: (vpnDownloadUrlSetting?.value ?? DEFAULT_VPN_DOWNLOAD_URL).trim(),
      desktopWallpaperEnabled: this.parseBooleanSetting(
        desktopWallpaperEnabledSetting?.value,
        false,
      ),
      desktopWallpaperUrl: (desktopWallpaperUrlSetting?.value ?? '').trim(),
      desktopWallpaperStyle: (desktopWallpaperStyleSetting?.value ?? DEFAULT_DESKTOP_WALLPAPER_STYLE).trim(),
      ramCleanerEnabled: this.parseBooleanSetting(
        ramCleanerEnabledSetting?.value,
        DEFAULT_RAM_CLEANER_ENABLED,
      ),
      autoCleanRamOnLock: this.parseBooleanSetting(
        autoCleanRamOnLockSetting?.value,
        DEFAULT_AUTO_CLEAN_RAM_ON_LOCK,
      ),
      lockScreenAnnouncementEnabled: this.parseBooleanSetting(
        announcementEnabledSetting?.value,
        false,
      ),
      lockScreenAnnouncementTitle: (announcementTitleSetting?.value ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE).trim(),
      lockScreenAnnouncementSubtitle: (announcementSubtitleSetting?.value ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE).trim(),
      lockScreenAnnouncementContent: (announcementContentSetting?.value ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT).trim(),
      lockScreenAnnouncementTitleSize: Number(announcementTitleSizeSetting?.value) || DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE,
      lockScreenAnnouncementContentSize: Number(announcementContentSizeSetting?.value) || DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE,
      lockScreenAnnouncementTitleColor: (announcementTitleColorSetting?.value ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR).trim(),
      lockScreenAnnouncementSubtitleColor: (announcementSubtitleColorSetting?.value ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR).trim(),
      lockScreenAnnouncementShadowMode: (announcementShadowModeSetting?.value ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE).trim(),
      lockScreenTopLeftEnabled: this.parseBooleanSetting(
        topLeftEnabledSetting?.value,
        DEFAULT_LOCK_SCREEN_TOP_LEFT_ENABLED,
      ),
      lockScreenTopLeftText: (topLeftTextSetting?.value ?? DEFAULT_LOCK_SCREEN_TOP_LEFT_TEXT).trim(),
      lockScreenTopLeftFontSize: Number(topLeftFontSizeSetting?.value) || DEFAULT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE,
      lockScreenTopLeftColor: (topLeftColorSetting?.value ?? DEFAULT_LOCK_SCREEN_TOP_LEFT_COLOR).trim(),
      lockScreenBottomLeftEnabled: this.parseBooleanSetting(
        bottomLeftEnabledSetting?.value,
        DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_ENABLED,
      ),
      lockScreenBottomLeftText: (bottomLeftTextSetting?.value ?? DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_TEXT).trim(),
      lockScreenBottomLeftFontSize: Number(bottomLeftFontSizeSetting?.value) || DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE,
      lockScreenBottomLeftColor: (bottomLeftColorSetting?.value ?? DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_COLOR).trim(),
      adminOnline: this.realtime.hasAdminSocket(),
      serverTime: new Date().toISOString(),
    };
  }

  async setClientRuntimeSettings(payload: SetClientRuntimeSettingsDto) {
    const hasReadyMinutes = payload.readyAutoShutdownMinutes !== undefined;
    const hasLockScreenMode = payload.lockScreenBackgroundMode !== undefined;
    const hasLockScreenUrl = payload.lockScreenBackgroundUrl !== undefined;
    const hasAllowMemberWithdraw = payload.allowMemberWithdraw !== undefined;
    const hasAllowMemberTopupRequest = payload.allowMemberTopupRequest !== undefined;
    const hasAutoApproveMemberTopup = payload.autoApproveMemberTopup !== undefined;
    const hasAllowClientSelfRegister = payload.allowClientSelfRegister !== undefined;
    const hasAllowClientSystemTab = payload.allowClientSystemTab !== undefined;
    const hasLockScreenInterval = payload.lockScreenIntervalSeconds !== undefined;
    const hasAutoCollapseInterval = payload.autoCollapseIntervalSeconds !== undefined;
    const hasGameLauncherPath = payload.gameLauncherPath !== undefined;
    const hasVietQrBankId = payload.vietQrBankId !== undefined;
    const hasVietQrAccountNo = payload.vietQrAccountNo !== undefined;
    const hasVietQrAccountName = payload.vietQrAccountName !== undefined;
    const hasMaxMemberTopupAmount = payload.maxMemberTopupAmount !== undefined;
    const hasVpnEnabled = payload.vpnEnabled !== undefined;
    const hasVpnLocalInstallerPath = payload.vpnLocalInstallerPath !== undefined;
    const hasVpnDownloadUrl = payload.vpnDownloadUrl !== undefined;
    const hasDesktopWallpaperEnabled = payload.desktopWallpaperEnabled !== undefined;
    const hasDesktopWallpaperUrl = payload.desktopWallpaperUrl !== undefined;
    const hasDesktopWallpaperStyle = payload.desktopWallpaperStyle !== undefined;
    const hasRamCleanerEnabled = payload.ramCleanerEnabled !== undefined;
    const hasAutoCleanRamOnLock = payload.autoCleanRamOnLock !== undefined;
    const hasLockScreenAnnouncementEnabled = payload.lockScreenAnnouncementEnabled !== undefined;
    const hasLockScreenAnnouncementTitle = payload.lockScreenAnnouncementTitle !== undefined;
    const hasLockScreenAnnouncementSubtitle = payload.lockScreenAnnouncementSubtitle !== undefined;
    const hasLockScreenAnnouncementContent = payload.lockScreenAnnouncementContent !== undefined;
    const hasLockScreenAnnouncementTitleSize = payload.lockScreenAnnouncementTitleSize !== undefined;
    const hasLockScreenAnnouncementContentSize = payload.lockScreenAnnouncementContentSize !== undefined;
    const hasLockScreenAnnouncementTitleColor = payload.lockScreenAnnouncementTitleColor !== undefined;
    const hasLockScreenAnnouncementSubtitleColor = payload.lockScreenAnnouncementSubtitleColor !== undefined;
    const hasLockScreenAnnouncementShadowMode = payload.lockScreenAnnouncementShadowMode !== undefined;
    const hasLockScreenTopLeftEnabled = payload.lockScreenTopLeftEnabled !== undefined;
    const hasLockScreenTopLeftText = payload.lockScreenTopLeftText !== undefined;
    const hasLockScreenTopLeftFontSize = payload.lockScreenTopLeftFontSize !== undefined;
    const hasLockScreenTopLeftColor = payload.lockScreenTopLeftColor !== undefined;
    const hasLockScreenBottomLeftEnabled = payload.lockScreenBottomLeftEnabled !== undefined;
    const hasLockScreenBottomLeftText = payload.lockScreenBottomLeftText !== undefined;
    const hasLockScreenBottomLeftFontSize = payload.lockScreenBottomLeftFontSize !== undefined;
    const hasLockScreenBottomLeftColor = payload.lockScreenBottomLeftColor !== undefined;

    if (
      !hasReadyMinutes &&
      !hasLockScreenMode &&
      !hasLockScreenUrl &&
      !hasAllowMemberWithdraw &&
      !hasAllowMemberTopupRequest &&
      !hasAutoApproveMemberTopup &&
      !hasAllowClientSelfRegister &&
      !hasAllowClientSystemTab &&
      !hasLockScreenInterval &&
      !hasAutoCollapseInterval &&
      !hasGameLauncherPath &&
      !hasVietQrBankId &&
      !hasVietQrAccountNo &&
      !hasVietQrAccountName &&
      !hasMaxMemberTopupAmount &&
      !hasVpnEnabled &&
      !hasVpnLocalInstallerPath &&
      !hasVpnDownloadUrl &&
      !hasDesktopWallpaperEnabled &&
      !hasDesktopWallpaperUrl &&
      !hasDesktopWallpaperStyle &&
      !hasRamCleanerEnabled &&
      !hasAutoCleanRamOnLock &&
      !hasLockScreenAnnouncementEnabled &&
      !hasLockScreenAnnouncementTitle &&
      !hasLockScreenAnnouncementSubtitle &&
      !hasLockScreenAnnouncementContent &&
      !hasLockScreenAnnouncementTitleSize &&
      !hasLockScreenAnnouncementContentSize &&
      !hasLockScreenAnnouncementTitleColor &&
      !hasLockScreenAnnouncementSubtitleColor &&
      !hasLockScreenAnnouncementShadowMode &&
      !hasLockScreenTopLeftEnabled &&
      !hasLockScreenTopLeftText &&
      !hasLockScreenTopLeftFontSize &&
      !hasLockScreenTopLeftColor &&
      !hasLockScreenBottomLeftEnabled &&
      !hasLockScreenBottomLeftText &&
      !hasLockScreenBottomLeftFontSize &&
      !hasLockScreenBottomLeftColor
    ) {
      throw new BadRequestException('Khong co du lieu cai dat de cap nhat');
    }

    if (hasReadyMinutes) {
      const minutes = Math.min(
        20,
        Math.max(0, Math.round(payload.readyAutoShutdownMinutes as number)),
      );
      await this.prisma.pricingConfig.upsert({
        where: { name: CLIENT_READY_AUTO_SHUTDOWN_KEY },
        update: {
          pricePerMinute: minutes,
          isActive: true,
        },
        create: {
          name: CLIENT_READY_AUTO_SHUTDOWN_KEY,
          pricePerMinute: minutes,
          isActive: true,
        },
      });
    }

    if (hasLockScreenMode) {
      const mode = this.normalizeLockScreenBackgroundMode(
        payload.lockScreenBackgroundMode,
      );
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_BACKGROUND_MODE_KEY },
        update: { value: mode },
        create: { key: CLIENT_LOCK_SCREEN_BACKGROUND_MODE_KEY, value: mode },
      });
    }

    if (hasLockScreenUrl) {
      const url = (payload.lockScreenBackgroundUrl ?? '').trim().slice(0, 2048);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_BACKGROUND_URL_KEY },
        update: { value: url },
        create: { key: CLIENT_LOCK_SCREEN_BACKGROUND_URL_KEY, value: url },
      });
    }

    if (hasAllowMemberWithdraw) {
      const allowMemberWithdraw = payload.allowMemberWithdraw === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_MEMBER_WITHDRAW_ENABLED_KEY },
        update: { value: allowMemberWithdraw ? 'true' : 'false' },
        create: {
          key: CLIENT_MEMBER_WITHDRAW_ENABLED_KEY,
          value: allowMemberWithdraw ? 'true' : 'false',
        },
      });
    }

    if (hasAllowMemberTopupRequest) {
      const allowMemberTopupRequest = payload.allowMemberTopupRequest === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY },
        update: { value: allowMemberTopupRequest ? 'true' : 'false' },
        create: {
          key: CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY,
          value: allowMemberTopupRequest ? 'true' : 'false',
        },
      });
    }

    if (hasAutoApproveMemberTopup) {
      const autoApproveMemberTopup = payload.autoApproveMemberTopup === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_AUTO_APPROVE_MEMBER_TOPUP_KEY },
        update: { value: autoApproveMemberTopup ? 'true' : 'false' },
        create: {
          key: CLIENT_AUTO_APPROVE_MEMBER_TOPUP_KEY,
          value: autoApproveMemberTopup ? 'true' : 'false',
        },
      });
    }

    if (hasAllowClientSelfRegister) {
      const allowClientSelfRegister = payload.allowClientSelfRegister === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_ALLOW_SELF_REGISTER_KEY },
        update: { value: allowClientSelfRegister ? 'true' : 'false' },
        create: {
          key: CLIENT_ALLOW_SELF_REGISTER_KEY,
          value: allowClientSelfRegister ? 'true' : 'false',
        },
      });
    }

    if (hasAllowClientSystemTab) {
      const allowClientSystemTab = payload.allowClientSystemTab === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_ALLOW_SYSTEM_TAB_KEY },
        update: { value: allowClientSystemTab ? 'true' : 'false' },
        create: {
          key: CLIENT_ALLOW_SYSTEM_TAB_KEY,
          value: allowClientSystemTab ? 'true' : 'false',
        },
      });
    }

    if (hasLockScreenInterval) {
      const interval = Math.max(1, Math.round(payload.lockScreenIntervalSeconds as number));
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_INTERVAL_SECONDS_KEY },
        update: { value: interval.toString() },
        create: { key: CLIENT_LOCK_SCREEN_INTERVAL_SECONDS_KEY, value: interval.toString() },
      });
    }

    if (hasAutoCollapseInterval) {
      const interval = Math.max(0, Math.round(payload.autoCollapseIntervalSeconds as number));
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_AUTO_COLLAPSE_INTERVAL_SECONDS_KEY },
        update: { value: interval.toString() },
        create: { key: CLIENT_AUTO_COLLAPSE_INTERVAL_SECONDS_KEY, value: interval.toString() },
      });
    }

    if (hasGameLauncherPath) {
      const pathValue = (payload.gameLauncherPath ?? '').trim().slice(0, 2048);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_GAME_LAUNCHER_PATH_KEY },
        update: { value: pathValue },
        create: { key: CLIENT_GAME_LAUNCHER_PATH_KEY, value: pathValue },
      });
    }

    if (hasVietQrBankId) {
      const val = (payload.vietQrBankId ?? '').trim().slice(0, 50);
      await this.prisma.appSetting.upsert({
        where: { key: VIETQR_BANK_ID_KEY },
        update: { value: val },
        create: { key: VIETQR_BANK_ID_KEY, value: val },
      });
    }

    if (hasVietQrAccountNo) {
      const val = (payload.vietQrAccountNo ?? '').trim().slice(0, 100);
      await this.prisma.appSetting.upsert({
        where: { key: VIETQR_ACCOUNT_NO_KEY },
        update: { value: val },
        create: { key: VIETQR_ACCOUNT_NO_KEY, value: val },
      });
    }

    if (hasVietQrAccountName) {
      const val = (payload.vietQrAccountName ?? '').trim().slice(0, 150);
      await this.prisma.appSetting.upsert({
        where: { key: VIETQR_ACCOUNT_NAME_KEY },
        update: { value: val },
        create: { key: VIETQR_ACCOUNT_NAME_KEY, value: val },
      });
    }

    if (hasMaxMemberTopupAmount) {
      const maxVal = Math.max(1000, Math.floor(payload.maxMemberTopupAmount!));
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_MAX_MEMBER_TOPUP_AMOUNT_KEY },
        update: { value: maxVal.toString() },
        create: { key: CLIENT_MAX_MEMBER_TOPUP_AMOUNT_KEY, value: maxVal.toString() },
      });
    }

    if (hasVpnEnabled) {
      const vpnEnabled = payload.vpnEnabled === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_VPN_ENABLED_KEY },
        update: { value: vpnEnabled ? 'true' : 'false' },
        create: {
          key: CLIENT_VPN_ENABLED_KEY,
          value: vpnEnabled ? 'true' : 'false',
        },
      });
    }

    if (hasVpnLocalInstallerPath) {
      const pathValue = (payload.vpnLocalInstallerPath ?? '').trim().slice(0, 2048);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_VPN_LOCAL_INSTALLER_PATH_KEY },
        update: { value: pathValue },
        create: { key: CLIENT_VPN_LOCAL_INSTALLER_PATH_KEY, value: pathValue },
      });
    }

    if (hasVpnDownloadUrl) {
      const urlValue = (payload.vpnDownloadUrl ?? '').trim().slice(0, 2048);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_VPN_DOWNLOAD_URL_KEY },
        update: { value: urlValue },
        create: { key: CLIENT_VPN_DOWNLOAD_URL_KEY, value: urlValue },
      });
    }

    if (hasDesktopWallpaperEnabled) {
      const desktopWallpaperEnabled = payload.desktopWallpaperEnabled === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_DESKTOP_WALLPAPER_ENABLED_KEY },
        update: { value: desktopWallpaperEnabled ? 'true' : 'false' },
        create: {
          key: CLIENT_DESKTOP_WALLPAPER_ENABLED_KEY,
          value: desktopWallpaperEnabled ? 'true' : 'false',
        },
      });
    }

    if (hasDesktopWallpaperUrl) {
      const urlValue = (payload.desktopWallpaperUrl ?? '').trim().slice(0, 2048);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_DESKTOP_WALLPAPER_URL_KEY },
        update: { value: urlValue },
        create: { key: CLIENT_DESKTOP_WALLPAPER_URL_KEY, value: urlValue },
      });
    }

    if (hasDesktopWallpaperStyle) {
      const rawStyle = (payload.desktopWallpaperStyle ?? DEFAULT_DESKTOP_WALLPAPER_STYLE).trim().toLowerCase();
      const style = ['fill', 'fit', 'stretch'].includes(rawStyle)
        ? rawStyle
        : DEFAULT_DESKTOP_WALLPAPER_STYLE;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_DESKTOP_WALLPAPER_STYLE_KEY },
        update: { value: style },
        create: { key: CLIENT_DESKTOP_WALLPAPER_STYLE_KEY, value: style },
      });
    }

    if (hasRamCleanerEnabled) {
      const ramCleanerEnabled = payload.ramCleanerEnabled === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_RAM_CLEANER_ENABLED_KEY },
        update: { value: ramCleanerEnabled ? 'true' : 'false' },
        create: {
          key: CLIENT_RAM_CLEANER_ENABLED_KEY,
          value: ramCleanerEnabled ? 'true' : 'false',
        },
      });
    }

    if (hasAutoCleanRamOnLock) {
      const autoCleanRamOnLock = payload.autoCleanRamOnLock === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_AUTO_CLEAN_RAM_ON_LOCK_KEY },
        update: { value: autoCleanRamOnLock ? 'true' : 'false' },
        create: {
          key: CLIENT_AUTO_CLEAN_RAM_ON_LOCK_KEY,
          value: autoCleanRamOnLock ? 'true' : 'false',
        },
      });
    }

    if (hasLockScreenAnnouncementEnabled) {
      const val = payload.lockScreenAnnouncementEnabled === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_ENABLED_KEY },
        update: { value: val ? 'true' : 'false' },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_ENABLED_KEY,
          value: val ? 'true' : 'false',
        },
      });
    }

    if (hasLockScreenAnnouncementTitle) {
      const val = (payload.lockScreenAnnouncementTitle ?? '').trim().slice(0, 500);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenAnnouncementSubtitle) {
      const val = (payload.lockScreenAnnouncementSubtitle ?? '').trim().slice(0, 500);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenAnnouncementContent) {
      const val = (payload.lockScreenAnnouncementContent ?? '').trim().slice(0, 2000);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenAnnouncementTitleSize) {
      const val = Math.max(12, Math.min(72, Math.round(Number(payload.lockScreenAnnouncementTitleSize) || DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE)));
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE_KEY },
        update: { value: String(val) },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_SIZE_KEY,
          value: String(val),
        },
      });
    }

    if (hasLockScreenAnnouncementContentSize) {
      const val = Math.max(10, Math.min(36, Math.round(Number(payload.lockScreenAnnouncementContentSize) || DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE)));
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE_KEY },
        update: { value: String(val) },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_CONTENT_SIZE_KEY,
          value: String(val),
        },
      });
    }

    if (hasLockScreenAnnouncementTitleColor) {
      const val = (payload.lockScreenAnnouncementTitleColor ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR).trim().slice(0, 50);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_TITLE_COLOR_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenAnnouncementSubtitleColor) {
      const val = (payload.lockScreenAnnouncementSubtitleColor ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR).trim().slice(0, 50);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SUBTITLE_COLOR_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenAnnouncementShadowMode) {
      const val = (payload.lockScreenAnnouncementShadowMode ?? DEFAULT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE).trim().slice(0, 50);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_ANNOUNCEMENT_SHADOW_MODE_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenTopLeftEnabled) {
      const val = payload.lockScreenTopLeftEnabled === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_ENABLED_KEY },
        update: { value: val ? 'true' : 'false' },
        create: {
          key: CLIENT_LOCK_SCREEN_TOP_LEFT_ENABLED_KEY,
          value: val ? 'true' : 'false',
        },
      });
    }

    if (hasLockScreenTopLeftText) {
      const val = (payload.lockScreenTopLeftText ?? '').trim().slice(0, 1000);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_TEXT_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_TOP_LEFT_TEXT_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenTopLeftFontSize) {
      const val = Math.max(10, Math.min(60, Math.round(Number(payload.lockScreenTopLeftFontSize) || DEFAULT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE)));
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE_KEY },
        update: { value: String(val) },
        create: {
          key: CLIENT_LOCK_SCREEN_TOP_LEFT_FONT_SIZE_KEY,
          value: String(val),
        },
      });
    }

    if (hasLockScreenTopLeftColor) {
      const val = (payload.lockScreenTopLeftColor ?? DEFAULT_LOCK_SCREEN_TOP_LEFT_COLOR).trim().slice(0, 50);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_TOP_LEFT_COLOR_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_TOP_LEFT_COLOR_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenBottomLeftEnabled) {
      const val = payload.lockScreenBottomLeftEnabled === true;
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_ENABLED_KEY },
        update: { value: val ? 'true' : 'false' },
        create: {
          key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_ENABLED_KEY,
          value: val ? 'true' : 'false',
        },
      });
    }

    if (hasLockScreenBottomLeftText) {
      const val = (payload.lockScreenBottomLeftText ?? '').trim().slice(0, 1000);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_TEXT_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_TEXT_KEY,
          value: val,
        },
      });
    }

    if (hasLockScreenBottomLeftFontSize) {
      const val = Math.max(10, Math.min(60, Math.round(Number(payload.lockScreenBottomLeftFontSize) || DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE)));
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE_KEY },
        update: { value: String(val) },
        create: {
          key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_FONT_SIZE_KEY,
          value: String(val),
        },
      });
    }

    if (hasLockScreenBottomLeftColor) {
      const val = (payload.lockScreenBottomLeftColor ?? DEFAULT_LOCK_SCREEN_BOTTOM_LEFT_COLOR).trim().slice(0, 50);
      await this.prisma.appSetting.upsert({
        where: { key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_COLOR_KEY },
        update: { value: val },
        create: {
          key: CLIENT_LOCK_SCREEN_BOTTOM_LEFT_COLOR_KEY,
          value: val,
        },
      });
    }

    const updatedSettings = await this.getClientRuntimeSettings();
    this.realtime.emitToAll('pricing.client_settings.changed', updatedSettings);
    return updatedSettings;
  }

  async uploadLockScreenMedia(
    file: any,
    modeRaw: string | undefined,
    apiBaseUrl: string,
  ) {
    const mode = this.normalizeLockScreenBackgroundMode(modeRaw);
    if (mode === 'none') {
      throw new BadRequestException(
        'Mode lock screen khong hop le. Chi chap nhan image/video',
      );
    }

    if (!file?.buffer?.length) {
      throw new BadRequestException('File upload rong');
    }

    if (file.size <= 0 || file.size > MAX_LOCK_SCREEN_MEDIA_SIZE_BYTES) {
      throw new BadRequestException(
        `Kich thuoc file khong hop le (toi da ${Math.floor(MAX_LOCK_SCREEN_MEDIA_SIZE_BYTES / (1024 * 1024))}MB)`,
      );
    }

    const extension = this.resolveLockScreenMediaExtension(
      file.originalname,
      file.mimetype,
      mode,
    );
    if (!extension) {
      throw new BadRequestException(
        'Dinh dang file khong ho tro cho lock screen',
      );
    }

    await fs.mkdir(LOCK_SCREEN_MEDIA_DIR, { recursive: true });

    const suffix = Math.random().toString(36).slice(2, 8);
    const fileName = `${Date.now()}-${suffix}${extension}`;
    const fullPath = path.join(LOCK_SCREEN_MEDIA_DIR, fileName);
    await fs.writeFile(fullPath, file.buffer);

    const mediaUrl = `${apiBaseUrl}/pricing/client-settings/lock-screen-media/${encodeURIComponent(fileName)}`;
    return {
      lockScreenBackgroundUrl: mediaUrl,
    } as any;
  }

  async writeLockScreenMediaToResponse(
    fileNameRaw: string,
    response: Response,
  ) {
    const safeFileName = path.basename(fileNameRaw ?? '').trim();
    if (!safeFileName) {
      throw new NotFoundException('Khong tim thay file');
    }

    const fullPath = path.join(LOCK_SCREEN_MEDIA_DIR, safeFileName);
    try {
      await fs.access(fullPath);
    } catch {
      throw new NotFoundException('Khong tim thay file');
    }

    const extension = path.extname(fullPath).toLowerCase();
    const contentType = this.getLockScreenMediaContentType(extension);
    response.setHeader('Content-Type', contentType);
    response.setHeader('Cache-Control', 'public, max-age=3600');
    return response.sendFile(fullPath);
  }

  async uploadDesktopWallpaper(
    file: Express.Multer.File,
    apiBaseUrl: string,
  ): Promise<string> {
    if (!file || !file.buffer || !file.buffer.length) {
      throw new BadRequestException('File upload không hợp lệ hoặc rỗng');
    }

    if (file.size <= 0 || file.size > MAX_WALLPAPER_SIZE_BYTES) {
      throw new BadRequestException(
        `Kích thước file không hợp lệ (tối đa ${Math.floor(MAX_WALLPAPER_SIZE_BYTES / (1024 * 1024))}MB)`,
      );
    }

    const extFromName = path.extname(file.originalname || '').toLowerCase();
    const extFromMime =
      {
        'image/jpeg': '.jpg',
        'image/png': '.png',
        'image/webp': '.webp',
        'image/bmp': '.bmp',
      }[file.mimetype?.toLowerCase()] || '';

    const ext = extFromName || extFromMime;
    const allowedExts = new Set(['.jpg', '.jpeg', '.png', '.webp', '.bmp']);
    if (!allowedExts.has(ext)) {
      throw new BadRequestException(
        'Định dạng file không hỗ trợ cho hình nền máy trạm (chỉ hỗ trợ .jpg, .jpeg, .png, .webp, .bmp)',
      );
    }

    await fs.mkdir(DESKTOP_WALLPAPER_DIR, { recursive: true });

    const randomSuffix = Math.random().toString(36).substring(2, 8);
    const fileName = `wallpaper_${Date.now()}_${randomSuffix}${ext}`;
    const fullPath = path.join(DESKTOP_WALLPAPER_DIR, fileName);
    await fs.writeFile(fullPath, file.buffer);

    const normalizedBase = apiBaseUrl.replace(/\/+$/, '');
    const url = normalizedBase.endsWith('/api/v1')
      ? `${normalizedBase}/pricing/client-settings/desktop-wallpaper-media/${fileName}`
      : `${normalizedBase}/api/v1/pricing/client-settings/desktop-wallpaper-media/${fileName}`;

    return url;
  }

  async writeDesktopWallpaperToResponse(
    fileNameRaw: string,
    response: Response,
  ) {
    const safeFileName = path.basename(fileNameRaw ?? '').trim();
    if (!safeFileName) {
      throw new NotFoundException('Không tìm thấy file hình nền');
    }

    const fullPath = path.join(DESKTOP_WALLPAPER_DIR, safeFileName);
    try {
      await fs.access(fullPath);
    } catch {
      throw new NotFoundException('Không tìm thấy file hình nền');
    }

    const extension = path.extname(fullPath).toLowerCase();
    const contentType =
      {
        '.jpg': 'image/jpeg',
        '.jpeg': 'image/jpeg',
        '.png': 'image/png',
        '.webp': 'image/webp',
        '.bmp': 'image/bmp',
      }[extension] ?? 'application/octet-stream';

    response.setHeader('Content-Type', contentType);
    response.setHeader('Cache-Control', 'public, max-age=86400');
    return response.sendFile(fullPath);
  }

  async setDefaultRate(payload: SetDefaultRateDto) {
    const hourlyRate = this.roundRate(payload.hourlyRate);
    const memberHourlyRate = payload.memberHourlyRate !== undefined
      ? this.roundRate(payload.memberHourlyRate)
      : undefined;
    const defaultGroup = await this.ensureDefaultGroup();

    const updated = await this.prisma.pcGroup.update({
      where: { id: defaultGroup.id },
      data: {
        hourlyRate,
        ...(memberHourlyRate !== undefined ? { memberHourlyRate } : {}),
      },
    });

    return {
      id: updated.id,
      name: updated.name,
      hourlyRate: Number(updated.hourlyRate),
      memberHourlyRate: Number(updated.memberHourlyRate),
      isDefault: updated.isDefault,
    };
  }

  async createGroup(payload: CreateGroupRateDto) {
    const name = payload.name.trim();
    const hourlyRate = this.roundRate(payload.hourlyRate);
    const memberHourlyRate = this.roundRate(payload.memberHourlyRate);
    if (!name) {
      throw new BadRequestException('Tên nhóm không hợp lệ');
    }

    try {
      const created = await this.prisma.pcGroup.create({
        data: {
          name,
          hourlyRate,
          memberHourlyRate,
          isDefault: false,
        },
      });

      return {
        id: created.id,
        name: created.name,
        hourlyRate: Number(created.hourlyRate),
        memberHourlyRate: Number(created.memberHourlyRate),
        isDefault: created.isDefault,
      };
    } catch (error) {
      if (
        error instanceof Prisma.PrismaClientKnownRequestError &&
        error.code === 'P2002'
      ) {
        throw new ConflictException('Tên nhóm máy đã tồn tại');
      }

      throw error;
    }
  }

  async updateGroup(groupId: string, payload: UpdateGroupRateDto) {
    const existing = await this.prisma.pcGroup.findUnique({
      where: { id: groupId },
    });
    if (!existing) {
      throw new NotFoundException('Không tìm thấy nhóm máy');
    }

    const data: Prisma.PcGroupUpdateInput = {};
    if (payload.name !== undefined) {
      const trimmed = payload.name.trim();
      if (!trimmed) {
        throw new BadRequestException('Tên nhóm không hợp lệ');
      }

      data.name = trimmed;
    }

    if (payload.hourlyRate !== undefined) {
      data.hourlyRate = this.roundRate(payload.hourlyRate);
    }

    if (payload.memberHourlyRate !== undefined) {
      data.memberHourlyRate = this.roundRate(payload.memberHourlyRate);
    }

    if (Object.keys(data).length === 0) {
      return {
        id: existing.id,
        name: existing.name,
        hourlyRate: Number(existing.hourlyRate),
        memberHourlyRate: Number(existing.memberHourlyRate),
        isDefault: existing.isDefault,
      };
    }

    try {
      const updated = await this.prisma.pcGroup.update({
        where: { id: groupId },
        data,
      });

      return {
        id: updated.id,
        name: updated.name,
        hourlyRate: Number(updated.hourlyRate),
        memberHourlyRate: Number(updated.memberHourlyRate),
        isDefault: updated.isDefault,
      };
    } catch (error) {
      if (
        error instanceof Prisma.PrismaClientKnownRequestError &&
        error.code === 'P2002'
      ) {
        throw new ConflictException('Tên nhóm máy đã tồn tại');
      }

      throw error;
    }
  }

  async deleteGroup(groupId: string) {
    const existing = await this.prisma.pcGroup.findUnique({
      where: { id: groupId },
      include: {
        _count: {
          select: { pcs: true },
        },
      },
    });

    if (!existing) {
      throw new NotFoundException('KhÃ´ng tÃ¬m tháº¥y nhÃ³m mÃ¡y');
    }

    if (existing.isDefault) {
      throw new BadRequestException('KhÃ´ng thá»ƒ xÃ³a nhÃ³m máº·c Ä‘á»‹nh');
    }

    const defaultGroup = await this.ensureDefaultGroup();
    if (defaultGroup.id === existing.id) {
      throw new BadRequestException('KhÃ´ng thá»ƒ xÃ³a nhÃ³m máº·c Ä‘á»‹nh');
    }

    await this.prisma.$transaction(async (tx) => {
      await tx.pc.updateMany({
        where: { groupId: existing.id },
        data: { groupId: defaultGroup.id },
      });

      await tx.pcGroup.delete({
        where: { id: existing.id },
      });
    });

    return {
      success: true,
      deletedGroupId: existing.id,
      reassignedMachineCount: existing._count.pcs,
      defaultGroupId: defaultGroup.id,
    };
  }

  async assignPcToGroup(pcId: string, payload: AssignPcGroupDto) {
    const [pc, group] = await Promise.all([
      this.prisma.pc.findUnique({ where: { id: pcId } }),
      this.prisma.pcGroup.findUnique({ where: { id: payload.groupId } }),
    ]);

    if (!pc) {
      throw new NotFoundException('Không tìm thấy máy trạm');
    }

    if (!group) {
      throw new NotFoundException('Không tìm thấy nhóm máy');
    }

    const updatedPc = await this.prisma.pc.update({
      where: { id: pc.id },
      data: { groupId: group.id },
      include: { group: true },
    });

    this.realtime.emitToAgent(updatedPc.agentId, 'agent.machine_info', {
      pcId: updatedPc.id,
      agentId: updatedPc.agentId,
      pcName: updatedPc.name,
      groupName: updatedPc.group?.name ?? 'Mặc định',
      hourlyRate: Number(updatedPc.group?.hourlyRate ?? 12000),
    });

    return {
      pcId: updatedPc.id,
      agentId: updatedPc.agentId,
      groupId: updatedPc.groupId,
      groupName: updatedPc.group?.name ?? null,
      hourlyRate: updatedPc.group ? Number(updatedPc.group.hourlyRate) : null,
      memberHourlyRate: updatedPc.group
        ? Number(updatedPc.group.memberHourlyRate)
        : null,
    };
  }

  private roundRate(value: number): number {
    if (!Number.isFinite(value) || value <= 0) {
      throw new BadRequestException('Giá giờ chơi không hợp lệ');
    }

    return Math.round(value * 100) / 100;
  }

  private normalizeLockScreenBackgroundMode(raw?: string | null): string {
    const normalized = (raw ?? '').trim().toLowerCase();
    if (normalized === 'image' || normalized === 'video') {
      return normalized;
    }

    return DEFAULT_LOCK_SCREEN_BACKGROUND_MODE;
  }

  private resolveLockScreenMediaExtension(
    originalName: string,
    mimeType: string | undefined,
    mode: string,
  ): string | null {
    const extFromName = path.extname(originalName ?? '').toLowerCase();
    const extFromMime = this.mapLockScreenMimeTypeToExtension(mimeType);
    const extension = extFromName || extFromMime;
    if (!extension) {
      return null;
    }

    const imageExts = new Set([
      '.jpg',
      '.jpeg',
      '.png',
      '.bmp',
      '.gif',
      '.webp',
    ]);
    const videoExts = new Set([
      '.mp4',
      '.webm',
      '.avi',
      '.mkv',
      '.mov',
      '.wmv',
      '.m4v',
    ]);

    if (mode === 'image' && !imageExts.has(extension)) {
      return null;
    }

    if (mode === 'video' && !videoExts.has(extension)) {
      return null;
    }

    return extension;
  }

  private mapLockScreenMimeTypeToExtension(
    mimeType: string | undefined,
  ): string {
    const normalized = (mimeType ?? '').trim().toLowerCase();
    return (
      {
        'image/jpeg': '.jpg',
        'image/png': '.png',
        'image/bmp': '.bmp',
        'image/gif': '.gif',
        'image/webp': '.webp',
        'video/mp4': '.mp4',
        'video/webm': '.webm',
        'video/x-msvideo': '.avi',
        'video/quicktime': '.mov',
        'video/x-matroska': '.mkv',
        'video/x-ms-wmv': '.wmv',
      }[normalized] ?? ''
    );
  }

  private getLockScreenMediaContentType(extension: string): string {
    return (
      {
        '.jpg': 'image/jpeg',
        '.jpeg': 'image/jpeg',
        '.png': 'image/png',
        '.bmp': 'image/bmp',
        '.gif': 'image/gif',
        '.webp': 'image/webp',
        '.mp4': 'video/mp4',
        '.webm': 'video/webm',
        '.avi': 'video/x-msvideo',
        '.mkv': 'video/x-matroska',
        '.mov': 'video/quicktime',
        '.wmv': 'video/x-ms-wmv',
        '.m4v': 'video/mp4',
      }[extension] ?? 'application/octet-stream'
    );
  }

  private async ensureClientRuntimeSettings() {
    return this.prisma.pricingConfig.upsert({
      where: { name: CLIENT_READY_AUTO_SHUTDOWN_KEY },
      update: {},
      create: {
        name: CLIENT_READY_AUTO_SHUTDOWN_KEY,
        pricePerMinute: DEFAULT_READY_AUTO_SHUTDOWN_MINUTES,
        isActive: true,
      },
    });
  }

  private async ensureMemberWithdrawSetting() {
    return this.prisma.appSetting.upsert({
      where: { key: CLIENT_MEMBER_WITHDRAW_ENABLED_KEY },
      update: {},
      create: {
        key: CLIENT_MEMBER_WITHDRAW_ENABLED_KEY,
        value: DEFAULT_MEMBER_WITHDRAW_ENABLED ? 'true' : 'false',
      },
    });
  }

  private async ensureMemberTopupRequestSetting() {
    return this.prisma.appSetting.upsert({
      where: { key: CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY },
      update: {},
      create: {
        key: CLIENT_MEMBER_TOPUP_REQUEST_ENABLED_KEY,
        value: DEFAULT_MEMBER_TOPUP_REQUEST_ENABLED ? 'true' : 'false',
      },
    });
  }

  private async ensureAllowClientSystemTabSetting() {
    return this.prisma.appSetting.upsert({
      where: { key: CLIENT_ALLOW_SYSTEM_TAB_KEY },
      update: {},
      create: {
        key: CLIENT_ALLOW_SYSTEM_TAB_KEY,
        value: DEFAULT_ALLOW_CLIENT_SYSTEM_TAB ? 'true' : 'false',
      },
    });
  }

  private parseBooleanSetting(value: string | null | undefined, fallback: boolean): boolean {
    const normalized = (value ?? '').trim().toLowerCase();
    if (normalized === 'true') {
      return true;
    }

    if (normalized === 'false') {
      return false;
    }

    return fallback;
  }

  private async ensureDefaultGroup() {
    const existingDefault = await this.prisma.pcGroup.findFirst({
      where: { isDefault: true },
      orderBy: { updatedAt: 'desc' },
    });
    if (existingDefault) {
      return existingDefault;
    }

    const sameNameGroup = await this.prisma.pcGroup.findFirst({
      where: { name: DEFAULT_GROUP_NAME },
    });

    if (sameNameGroup) {
      return this.prisma.$transaction(async (tx) => {
        await tx.pcGroup.updateMany({
          where: { isDefault: true },
          data: { isDefault: false },
        });

        return tx.pcGroup.update({
          where: { id: sameNameGroup.id },
          data: { isDefault: true },
        });
      });
    }

    return this.prisma.pcGroup.create({
      data: {
        name: DEFAULT_GROUP_NAME,
        hourlyRate: DEFAULT_HOURLY_RATE,
        memberHourlyRate: DEFAULT_MEMBER_HOURLY_RATE,
        isDefault: true,
      },
    });
  }

  async getPromotions() {
    const list = await this.prisma.timeBasedPromotion.findMany({
      orderBy: { createdAt: 'asc' },
    });

    if (list.length === 0) {
      const seeded = await this.prisma.timeBasedPromotion.create({
        data: {
          name: 'Khuyến mãi ngày thường (Giảm 10% T2 - T6)',
          daysOfWeek: [1, 2, 3, 4, 5],
          annualDates: [],
          startTime: '08:00',
          endTime: '16:00',
          discountPercent: 10,
          isActive: true,
        },
      });
      return [seeded];
    }

    return list;
  }

  async createPromotion(payload: any) {
    const name = (payload.name ?? '').trim();
    if (!name) {
      throw new BadRequestException('Tên chương trình khuyến mãi không hợp lệ');
    }

    return this.prisma.timeBasedPromotion.create({
      data: {
        name,
        daysOfWeek: Array.isArray(payload.daysOfWeek) ? payload.daysOfWeek : [1, 2, 3, 4, 5],
        annualDates: Array.isArray(payload.annualDates) ? payload.annualDates : [],
        startTime: payload.startTime || '08:00',
        endTime: payload.endTime || '16:00',
        discountPercent: Number(payload.discountPercent) || 0,
        isActive: payload.isActive !== undefined ? Boolean(payload.isActive) : true,
      },
    });
  }

  async updatePromotion(id: string, payload: any) {
    const existing = await this.prisma.timeBasedPromotion.findUnique({
      where: { id },
    });
    if (!existing) {
      throw new NotFoundException('Không tìm thấy chương trình khuyến mãi');
    }

    const data: any = {};
    if (payload.name !== undefined) data.name = payload.name.trim();
    if (payload.daysOfWeek !== undefined) data.daysOfWeek = payload.daysOfWeek;
    if (payload.annualDates !== undefined) data.annualDates = payload.annualDates;
    if (payload.startTime !== undefined) data.startTime = payload.startTime;
    if (payload.endTime !== undefined) data.endTime = payload.endTime;
    if (payload.discountPercent !== undefined) data.discountPercent = Number(payload.discountPercent);
    if (payload.isActive !== undefined) data.isActive = Boolean(payload.isActive);

    return this.prisma.timeBasedPromotion.update({
      where: { id },
      data,
    });
  }

  async deletePromotion(id: string) {
    const existing = await this.prisma.timeBasedPromotion.findUnique({
      where: { id },
    });
    if (!existing) {
      throw new NotFoundException('Không tìm thấy chương trình khuyến mãi');
    }

    await this.prisma.timeBasedPromotion.delete({
      where: { id },
    });

    return { success: true };
  }
}

