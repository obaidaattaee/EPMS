import { Composition, Folder } from "remotion";
import { MyComposition } from "./Composition";
import { EpmsLaunchPro, calculateProMetadata } from "./pro/EpmsLaunchPro";

export const RemotionRoot: React.FC = () => {
  return (
    <>
      <MyComposition />
      <Folder name="Pro">
        <Composition
          id="EpmsLaunchPro"
          component={EpmsLaunchPro}
          durationInFrames={1314}
          fps={30}
          width={1920}
          height={1080}
          defaultProps={{ lang: "en" }}
          calculateMetadata={calculateProMetadata}
        />
        <Composition
          id="EpmsLaunchProAr"
          component={EpmsLaunchPro}
          durationInFrames={1314}
          fps={30}
          width={1920}
          height={1080}
          defaultProps={{ lang: "ar" }}
          calculateMetadata={calculateProMetadata}
        />
      </Folder>
    </>
  );
};
